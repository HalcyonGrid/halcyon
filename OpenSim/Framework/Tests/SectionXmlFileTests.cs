using System;
using System.IO;
using System.Xml;
using Halcyon.Configuration;
using NUnit.Framework;
using OpenSim.Framework;

namespace OpenSim.Framework.Tests
{
    /// <summary>The asset set and library lists in bin/assets and bin/inventory: data files that keep their XML format.</summary>
    [TestFixture]
    public class SectionXmlFileTests
    {
        private string _path;

        [SetUp]
        public void SetUp() { _path = Path.Combine(Path.GetTempPath(), "halcyon-sections-" + Guid.NewGuid().ToString("N") + ".xml"); }

        [TearDown]
        public void TearDown() { File.Delete(_path); }

        [Test]
        public void SectionsAndKeysAreRead()
        {
            File.WriteAllText(_path, "<Nini>\n  <!-- a comment -->\n  <Section Name=\"My Asset Set\"><Key Name=\"file\" Value=\"My/My.xml\"/></Section>\n" +
                "  <Section Name=\"Other\"><Key Name=\"assetType\" Value=\"7\"/><Key Name=\"name\" Value=\"\"/></Section>\n</Nini>");

            ConfigSource source = SectionXmlFile.Read(_path);

            Assert.That(source.Configs.Count, Is.EqualTo(2));
            Assert.That(source.Configs[0].Name, Is.EqualTo("My Asset Set"));
            Assert.That(source.Configs[0].GetString("file"), Is.EqualTo("My/My.xml"));
            Assert.That(source.Configs[1].GetInt("assetType"), Is.EqualTo(7));
            Assert.That(source.Configs[1].GetString("name", "x"), Is.EqualTo(""));
        }

        [Test]
        public void ARepeatedSectionNameAddsToTheSectionAlreadyRead()
        {
            File.WriteAllText(_path, "<Nini>\n  <Section Name=\"Skin\"><Key Name=\"name\" Value=\"first\"/><Key Name=\"file\" Value=\"a.jp2\"/></Section>\n" +
                "  <Section Name=\"Shape\"><Key Name=\"name\" Value=\"s\"/></Section>\n" +
                "  <Section Name=\"Skin\"><Key Name=\"name\" Value=\"second\"/><Key Name=\"extra\" Value=\"x\"/></Section>\n</Nini>");

            ConfigSource source = SectionXmlFile.Read(_path);

            Assert.That(source.Configs.Count, Is.EqualTo(2));
            Assert.That(source.Configs[0].Name, Is.EqualTo("Skin"));
            Assert.That(source.Configs[0].GetString("name"), Is.EqualTo("second"), "a later value wins");
            Assert.That(source.Configs[0].GetString("file"), Is.EqualTo("a.jp2"), "a key only the first has is kept");
            Assert.That(source.Configs[0].GetString("extra"), Is.EqualTo("x"));
        }

        [Test]
        public void EveryShippedAssetListIsRead()
        {
            string root = Path.GetFullPath(Path.Combine(TestContext.CurrentContext.TestDirectory, "..", "..", "..", "..", "bin", "assets"));
            if (!Directory.Exists(root))
                Assert.Ignore("bin/assets not found from the test directory");

            // The simulator reads these on its first start; OpenSimAssetSet and TexturesAssetSet repeat section names.
            foreach (string file in Directory.GetFiles(root, "*.xml", SearchOption.AllDirectories))
                Assert.DoesNotThrow(() => SectionXmlFile.Read(file), file);
        }

        [Test]
        public void TheShippedListsAreRead()
        {
            string root = Path.GetFullPath(Path.Combine(TestContext.CurrentContext.TestDirectory, "..", "..", "..", "..", "bin"));
            string libraries = Path.Combine(root, "inventory", "Libraries.xml");
            if (!File.Exists(libraries))
                Assert.Ignore("bin/ not found from the test directory");

            ConfigSource source = SectionXmlFile.Read(libraries);
            Assert.That(source.Configs.Count, Is.GreaterThan(0));
            Assert.That(source.Configs[0].GetString("foldersFile"), Does.EndWith("Folders.xml"));
        }

        [Test]
        public void MalformedXmlIsAnXmlException()
        {
            File.WriteAllText(_path, "<Nini><Section Name=\"x\">");

            Assert.Throws<XmlException>(() => SectionXmlFile.Read(_path));
        }

        [Test]
        public void TheScriptsLibraryHoldsNoOpenSimOnlyScripts()
        {
            // HalcyonGrid/halcyon#128: osTextBoard, osWeatherMap and GrafittiBoard call functions Halcyon does not have.
            string root = Path.GetFullPath(Path.Combine(TestContext.CurrentContext.TestDirectory, "..", "..", "..", "..", "bin"));
            string folders = Path.Combine(root, "inventory", "ScriptsLibrary", "ScriptsLibraryFolders.xml");
            string items = Path.Combine(root, "inventory", "ScriptsLibrary", "ScriptsLibraryItems.xml");
            string assets = Path.Combine(root, "assets", "ScriptsAssetSet", "ScriptsAssetSet.xml");
            if (!File.Exists(folders) || !File.Exists(items) || !File.Exists(assets))
                Assert.Ignore("bin/ not found from the test directory");

            string[] removed = { "osTextBoard", "osWeatherMap", "GrafittiBoard" };
            ConfigSource folderSource = SectionXmlFile.Read(folders);
            ConfigSource itemSource = SectionXmlFile.Read(items);
            ConfigSource assetSource = SectionXmlFile.Read(assets);

            foreach (IConfig folder in folderSource.Configs)
                Assert.That(folder.GetString("name"), Is.Not.EqualTo("OpenSim Specific Scripts"));
            foreach (string name in removed)
            {
                Assert.That(itemSource.Configs[name], Is.Null, name + " in the library items");
                Assert.That(assetSource.Configs[name], Is.Null, name + " in the asset set");
                Assert.That(File.Exists(Path.Combine(root, "assets", "ScriptsAssetSet", name + ".lsl")), Is.False, name + ".lsl");
            }

            // and no item is left in a folder that is gone
            System.Collections.Generic.HashSet<string> folderIds = new System.Collections.Generic.HashSet<string>();
            foreach (IConfig folder in folderSource.Configs)
                folderIds.Add(folder.GetString("folderID"));
            foreach (IConfig item in itemSource.Configs)
                Assert.That(folderIds, Does.Contain(item.GetString("folderID")), "the folder of " + item.Name);
        }
    }
}

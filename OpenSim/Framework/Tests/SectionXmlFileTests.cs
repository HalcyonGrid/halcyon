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
    }
}

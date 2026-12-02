using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using Halcyon.Configuration;
using NUnit.Framework;
using Halcyon.Framework.Communications.Cache;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// The library's folder and item ids and the shipped asset sets' asset ids are stored in every grid's inventory and must never change
    /// (ADR 0039 K4); only names and file paths may. <c>library-and-asset-set-ids.txt</c> is the committed list of every one of them as
    /// <c>bin/</c> held them before the library and asset set folders were renamed (brief 46 stage B3); this test loads the shipped files
    /// and compares. A change to an id is deliberate and rewrites the list (<c>HALCYON_UPDATE_LIBRARY_IDS=1</c>), and is a migration.
    /// </summary>
    [TestFixture]
    public class LibraryAndAssetSetIdsTests
    {
        private static string Bin()
        {
            string bin = Path.GetFullPath(Path.Combine(TestContext.CurrentContext.TestDirectory, "..", "..", "..", "..", "bin"));
            if (!File.Exists(Path.Combine(bin, "inventory", "Libraries.xml")))
            {
                // A test that proves the ids did not change must not pass by not running: in CI (the CI variable is set) a missing bin/ fails it.
                if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CI")))
                    Assert.Fail("bin/ not found from the test directory (" + bin + "): the library and asset set ids were not checked");
                Assert.Ignore("bin/ not found from the test directory");
            }
            return bin;
        }

        private static string Fixture([CallerFilePath] string thisFile = "")
        {
            return Path.Combine(Path.GetDirectoryName(thisFile), "Fixtures", "library-and-asset-set-ids.txt");
        }

        /// <summary>One line per library folder and library item, and per asset of a shipped asset set; sorted, so the order of files does not matter.</summary>
        private static List<string> Ids(string bin)
        {
            var lines = new List<string>();

            // The library: loaded as the simulator and the user server load it.
            var root = new LibraryRootFolder(Path.Combine(bin, "inventory", "Libraries.xml"), "Library");
            foreach (InventoryFolderImpl folder in root.RequestSelfAndDescendentFolders().Values)
            {
                lines.Add("folder " + folder.ID + " parent " + folder.ParentID + " type " + folder.Type);
                foreach (InventoryItemBase item in folder.Items)
                    lines.Add("item " + item.ID + " asset " + item.AssetID + " folder " + item.Folder + " type " + item.AssetType + "/" + item.InvType);
            }

            // The asset sets: every file under bin/assets that lists assets (each section with an assetID), wherever the set's folder is.
            foreach (string file in Directory.GetFiles(Path.Combine(bin, "assets"), "*.xml", SearchOption.AllDirectories))
            {
                foreach (IConfig section in SectionXmlFile.Read(file).Configs)
                {
                    string id = section.GetString("assetID", null);
                    if (id != null)
                        lines.Add("asset " + id + " type " + section.GetString("assetType", "") + " file " + section.GetString("fileName", ""));
                }
            }

            lines.Sort(StringComparer.Ordinal);
            return lines;
        }

        [Test]
        public void EveryLibraryAndAssetSetIdIsTheOneTheGridsStored()
        {
            string bin = Bin();
            List<string> actual = Ids(bin);

            if (Environment.GetEnvironmentVariable("HALCYON_UPDATE_LIBRARY_IDS") == "1")
                File.WriteAllLines(Fixture(), actual);

            string[] expected = File.ReadAllLines(Fixture());
            Assert.That(expected, Is.Not.Empty);
            Assert.That(actual, Is.EqualTo(expected), "an id of the library or of a shipped asset set changed: that orphans what grids stored (ADR 0039 K4)");
        }

        [Test]
        public void EveryFileTheListsNameIsThere()
        {
            string bin = Bin();

            foreach (IConfig library in SectionXmlFile.Read(Path.Combine(bin, "inventory", "Libraries.xml")).Configs)
            {
                foreach (string key in new[] { "foldersFile", "itemsFile" })
                    Assert.That(File.Exists(Path.Combine(bin, "inventory", library.GetString(key, ""))), Is.True, library.Name + " " + key);
            }

            foreach (IConfig set in SectionXmlFile.Read(Path.Combine(bin, "assets", "AssetSets.xml")).Configs)
            {
                string listed = set.GetString("file", null);
                if (listed != null && set.Name != "My Asset Set")    // the template entry points at a set an operator adds
                    Assert.That(File.Exists(Path.Combine(bin, "assets", listed)), Is.True, set.Name);
            }

            // every file an asset set names is next to its list
            foreach (string file in Directory.GetFiles(Path.Combine(bin, "assets"), "*.xml", SearchOption.AllDirectories))
            {
                foreach (IConfig section in SectionXmlFile.Read(file).Configs)
                {
                    string name = section.GetString("fileName", null);
                    if (!string.IsNullOrEmpty(name))
                        Assert.That(File.Exists(Path.Combine(Path.GetDirectoryName(file), name)), Is.True, file + " " + name);
                }
            }
        }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Halcyon.Data;
using Halcyon.Framework;
using Halcyon.Framework.Communications.Cache;
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using NUnit.Framework;

namespace Halcyon.InventoryServer.Tests
{
    /// <summary>
    /// The library files the grid ships (<c>bin/inventory</c>), loaded as the inventory server loads them and fetched through both
    /// capabilities a viewer reads the library by (FetchLibDescendents2 and LibraryAPIv3): every item must arrive (handoff brief 59).
    /// </summary>
    [TestFixture]
    public class ShippedLibraryTests
    {
        private static readonly UUID TexturesFolder = new UUID("00000112-000f-0000-0000-000100bba001");

        private LibraryRootFolder m_library;
        private AisService m_ais;
        private FetchCapabilities m_fetch;
        private readonly UUID m_agent = UUID.Random();

        private static string Bin()
        {
            string bin = Path.GetFullPath(Path.Combine(TestContext.CurrentContext.TestDirectory, "..", "..", "..", "..", "bin"));
            if (!File.Exists(Path.Combine(bin, "inventory", "Libraries.xml")))
            {
                if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CI")))
                    Assert.Fail("bin/ not found from the test directory (" + bin + "): the shipped library was not checked");
                Assert.Ignore("bin/ not found from the test directory");
            }
            return bin;
        }

        [SetUp]
        public void SetUp()
        {
            m_library = new LibraryRootFolder(Path.Combine(Bin(), "inventory", "Libraries.xml"), "Library");
            MemoryInventoryStorage store = new MemoryInventoryStorage();
            m_ais = new AisService(new CheckedInventoryStorage(store), m_library, agent => new HashSet<UUID>(), 1000);
            m_fetch = new FetchCapabilities(new CheckedInventoryStorage(store), m_library);
        }

        [Test]
        public void ThePrerequisiteTheShippedTexturesFolderHoldsItems()
        {
            InventoryFolderImpl textures = m_library.FindFolder(TexturesFolder);
            Assert.That(textures, Is.Not.Null);
            Assert.That(textures.Items.Count, Is.GreaterThan(0));
        }

        [Test]
        public void FetchLibDescendents2AnswersTheItemsOfTheTexturesFolder()
        {
            InventoryFolderImpl textures = m_library.FindFolder(TexturesFolder);
            string request = "<llsd><map><key>folders</key><array><map><key>folder_id</key><uuid>" + TexturesFolder
                + "</uuid><key>fetch_items</key><boolean>1</boolean><key>fetch_folders</key><boolean>1</boolean></map></array></map></llsd>";
            byte[] reply = m_fetch.FetchInventoryDescendentsRequest(request, m_agent, new FetchFailures());
            OSDMap map = (OSDMap)OSDParser.DeserializeLLSDXml(reply);
            OSDMap folder = (OSDMap)((OSDArray)map["folders"])[0];
            Assert.That(((OSDArray)folder["items"]).Count, Is.EqualTo(textures.Items.Count));
        }

        private OSDMap FetchLibFolder(UUID folderId)
        {
            string request = "<llsd><map><key>folders</key><array><map><key>folder_id</key><uuid>" + folderId
                + "</uuid><key>fetch_items</key><boolean>1</boolean><key>fetch_folders</key><boolean>1</boolean></map></array></map></llsd>";
            byte[] reply = m_fetch.FetchInventoryDescendentsRequest(request, m_agent, new FetchFailures());
            return (OSDMap)((OSDArray)((OSDMap)OSDParser.DeserializeLLSDXml(reply))["folders"])[0];
        }

        [Test]
        public void FetchLibDescendents2ListsTheSubfoldersOfALibraryFolderAndCountsThem()
        {
            // The library root has a child folder per library file; the old answer had none (the library keeps its children
            // apart from the folder's SubFolders list, which only the database store fills), so a viewer asking by this path
            // was told the root was empty, and a count that left the folders out.
            InventoryFolderImpl root = m_library;
            Assert.That(root.RequestListOfFolderImpls().Count, Is.GreaterThan(10));

            OSDMap answer = FetchLibFolder(root.ID);
            OSDArray categories = (OSDArray)answer["categories"];
            Assert.That(categories.Select(c => ((OSDMap)c)["folder_id"].AsUUID()).OrderBy(id => id),
                Is.EqualTo(root.RequestListOfFolderImpls().Select(f => f.ID).OrderBy(id => id)));
            foreach (OSD category in categories)
                Assert.That(((OSDMap)category)["parent_id"].AsUUID(), Is.EqualTo(root.ID));
            Assert.That(answer["descendents"].AsInteger(), Is.EqualTo(root.Items.Count + root.RequestListOfFolderImpls().Count));
        }

        [Test]
        public void EveryLibraryFolderIsAnsweredWithItsItemsAndItsSubfolders()
        {
            int items = 0;
            foreach (InventoryFolderImpl folder in m_library.RequestSelfAndDescendentFolders().Values)
            {
                OSDMap answer = FetchLibFolder(folder.ID);
                Assert.That(((OSDArray)answer["items"]).Count, Is.EqualTo(folder.Items.Count), folder.Name);
                Assert.That(((OSDArray)answer["categories"]).Count, Is.EqualTo(folder.RequestListOfFolderImpls().Count), folder.Name);
                items += ((OSDArray)answer["items"]).Count;
            }
            Assert.That(items, Is.EqualTo(129), "the shipped library's items");
        }

        [Test]
        public void ALibraryFoldersVersionFollowsWhatItHoldsSoAViewersStaleCacheIsNotTrusted()
        {
            // A viewer keeps the library in its cache and trusts a folder whose version it still sees. Every library folder
            // said 1 whatever it held, so a viewer that once cached a library folder without its items (a library that was
            // served wrongly, or a library that has since gained items) never fetched it again.
            foreach (InventoryFolderImpl folder in m_library.RequestSelfAndDescendentFolders().Values)
                Assert.That(folder.Version, Is.GreaterThan(1), folder.Name + " says what a library with nothing in it said");

            string copy = Path.Combine(TestContext.CurrentContext.WorkDirectory, "b59-library-" + Guid.NewGuid().ToString("N"));
            try
            {
                CopyTree(Path.Combine(Bin(), "inventory"), copy);
                LibraryRootFolder same = new LibraryRootFolder(Path.Combine(copy, "Libraries.xml"), "Library");
                Assert.That(Versions(same), Is.EqualTo(Versions(m_library)), "the same files give the same versions, in every process that reads them");

                string items = Path.Combine(copy, "TexturesLibrary", "TexturesLibraryItems.xml");
                string text = File.ReadAllText(items);
                int first = text.IndexOf("<Section Name=\"4-tile2 Texture\">", StringComparison.Ordinal);
                int end = text.IndexOf("</Section>", first, StringComparison.Ordinal) + "</Section>".Length;
                File.WriteAllText(items, text.Remove(first, end - first));

                LibraryRootFolder changed = new LibraryRootFolder(Path.Combine(copy, "Libraries.xml"), "Library");
                Dictionary<UUID, int> before = Versions(m_library);
                Dictionary<UUID, int> after = Versions(changed);
                Assert.That(after[TexturesFolder], Is.Not.EqualTo(before[TexturesFolder]), "the folder that lost an item");
                Assert.That(after.Where(p => p.Key != TexturesFolder).Select(p => p.Value), Is.EqualTo(before.Where(p => p.Key != TexturesFolder).Select(p => p.Value)), "no other folder");
            }
            finally
            {
                if (Directory.Exists(copy))
                    Directory.Delete(copy, true);
            }
        }

        private static Dictionary<UUID, int> Versions(LibraryRootFolder library)
        {
            return library.RequestSelfAndDescendentFolders().OrderBy(p => p.Key).ToDictionary(p => p.Key, p => p.Value.Version);
        }

        private static void CopyTree(string from, string to)
        {
            Directory.CreateDirectory(to);
            foreach (string file in Directory.GetFiles(from))
                File.Copy(file, Path.Combine(to, Path.GetFileName(file)));
            foreach (string directory in Directory.GetDirectories(from))
                CopyTree(directory, Path.Combine(to, Path.GetFileName(directory)));
        }

        [Test]
        public void LibraryAPIv3AnswersEveryItemOfTheShippedLibraryFromTheRootAtFullDepth()
        {
            AisResult result = m_ais.Handle(new AisRequest
            {
                Method = "GET", AgentId = m_agent, SecureSessionId = UUID.Random(), Library = true,
                Path = new[] { "category", "root", "children" }, Query = new Dictionary<string, string> { ["depth"] = "*" },
            });
            Assert.That(result.Status, Is.EqualTo(200));
            int items = 0, folders = 0;
            Stack<OSDMap> pending = new Stack<OSDMap>();
            pending.Push((OSDMap)result.Body);
            while (pending.Count > 0)
            {
                OSDMap folder = pending.Pop();
                folders++;
                OSDMap embedded = (OSDMap)folder["_embedded"];
                items += ((OSDMap)embedded["items"]).Count;
                foreach (KeyValuePair<string, OSD> child in (OSDMap)embedded["categories"])
                    pending.Push((OSDMap)child.Value);
            }
            Assert.That(items, Is.EqualTo(129));
            Assert.That(folders, Is.EqualTo(20), "the library root and its 19 folders");
        }

        [Test]
        public void LibraryAPIv3AnswersTheItemsOfTheTexturesFolder()
        {
            InventoryFolderImpl textures = m_library.FindFolder(TexturesFolder);
            AisResult result = m_ais.Handle(new AisRequest
            {
                Method = "GET", AgentId = m_agent, SecureSessionId = UUID.Random(), Library = true,
                Path = new[] { "category", TexturesFolder.ToString(), "children" }, Query = new Dictionary<string, string> { ["depth"] = "0" },
            });
            Assert.That(result.Status, Is.EqualTo(200));
            OSDMap items = (OSDMap)((OSDMap)((OSDMap)result.Body)["_embedded"])["items"];
            Assert.That(items.Count, Is.EqualTo(textures.Items.Count));
        }
    }
}

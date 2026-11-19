using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using NUnit.Framework;

namespace Halcyon.IntegrationTests.Viewer
{
    /// <summary>
    /// The library a viewer sees (handoff brief 59 stage 1), end to end through the real inventory service (two copies behind a
    /// round-robin proxy): a login, then every library folder fetched by both capabilities a viewer reads the library by,
    /// <c>LibraryAPIv3</c> (AISv3) and <c>FetchLibDescendents2</c>. The shipped library (<c>bin/inventory</c>) has
    /// <see cref="ShippedItems"/> items in <see cref="ShippedFolders"/> folders below the library root; every one must arrive by each path,
    /// with its name, type, asset and permissions as the files say.
    /// </summary>
    [TestFixture]
    public class LibraryTests
    {
        /// <summary>The items the shipped library files hold (counted from the files; the library-ids fixture lists every one).</summary>
        public const int ShippedItems = 129;

        /// <summary>The folders below the library root.</summary>
        public const int ShippedFolders = 19;

        private static readonly UUID LibraryRoot = new UUID("00000112-000f-0000-0000-000100bba000");
        private static readonly UUID LibraryOwner = new UUID("11111111-1111-0000-0000-000100bba000");
        private static readonly UUID TexturesFolder = new UUID("00000112-000f-0000-0000-000100bba001");

        private static ViewerWorld World { get { return ViewerWorld.Current; } }

        /// <summary>Every folder and item of an AIS answer to the root at full depth.</summary>
        private static void Collect(OSDMap folder, Dictionary<UUID, OSDMap> folders, Dictionary<UUID, OSDMap> items)
        {
            folders[folder["category_id"].AsUUID()] = folder;
            if (!folder.ContainsKey("_embedded"))
                return;
            OSDMap embedded = (OSDMap)folder["_embedded"];
            foreach (KeyValuePair<string, OSD> item in (OSDMap)embedded["items"])
                items[new UUID(item.Key)] = (OSDMap)item.Value;
            foreach (KeyValuePair<string, OSD> child in (OSDMap)embedded["categories"])
                Collect((OSDMap)child.Value, folders, items);
        }

        private static async Task<(Dictionary<UUID, OSDMap> Folders, Dictionary<UUID, OSDMap> Items)> ByAis(ViewerSession viewer)
        {
            Uri library = await viewer.Capability("LibraryAPIv3");
            LlsdResponse response = await ViewerSession.GetLlsd(new Uri(library + "/category/root/children?depth=*"));
            Assert.That(response.Status, Is.EqualTo(HttpStatusCode.OK), response.Raw + "\n" + World.Logs());
            OSDMap root = (OSDMap)response.Body;
            Assert.That(root["category_id"].AsUUID(), Is.EqualTo(LibraryRoot));
            Dictionary<UUID, OSDMap> folders = new Dictionary<UUID, OSDMap>();
            Dictionary<UUID, OSDMap> items = new Dictionary<UUID, OSDMap>();
            Collect(root, folders, items);
            return (folders, items);
        }

        /// <summary>FetchLibDescendents2 for each folder, one request per folder as a viewer sends them: the items it answers by item id.</summary>
        private static async Task<Dictionary<UUID, OSDMap>> ByFetch(ViewerSession viewer, IEnumerable<UUID> folderIds)
        {
            Dictionary<UUID, OSDMap> items = new Dictionary<UUID, OSDMap>();
            foreach (UUID folderId in folderIds)
            {
                OSDMap folder = new OSDMap
                {
                    ["folder_id"] = OSD.FromUUID(folderId),
                    ["owner_id"] = OSD.FromUUID(LibraryOwner),
                    ["fetch_folders"] = OSD.FromBoolean(true),
                    ["fetch_items"] = OSD.FromBoolean(true),
                    ["sort_order"] = OSD.FromInteger(0),
                };
                LlsdResponse response = await viewer.PostCapability("FetchLibDescendents2", new OSDMap { ["folders"] = new OSDArray { folder } });
                Assert.That(response.Status, Is.EqualTo(HttpStatusCode.OK), response.Raw);
                OSDArray answered = (OSDArray)((OSDMap)response.Body)["folders"];
                Assert.That(answered.Count, Is.EqualTo(1), "an answer for library folder " + folderId);
                foreach (OSD item in (OSDArray)((OSDMap)answered[0])["items"])
                    items[((OSDMap)item)["item_id"].AsUUID()] = (OSDMap)item;
            }
            return items;
        }

        [Test]
        public async Task EveryLibraryItemArrivesThroughLibraryAPIv3()
        {
            ViewerAccount account = await World.CreateAccount();
            await using (ViewerSession viewer = await ViewerSession.LogIn(World, account))
            {
                var (folders, items) = await ByAis(viewer);
                Assert.That(folders.Count, Is.EqualTo(ShippedFolders + 1), "the library root and its folders");
                Assert.That(items.Count, Is.EqualTo(ShippedItems));
                AssertTextures(items);
            }
        }

        [Test]
        public async Task EveryLibraryItemArrivesThroughFetchLibDescendents2()
        {
            ViewerAccount account = await World.CreateAccount();
            await using (ViewerSession viewer = await ViewerSession.LogIn(World, account))
            {
                var (folders, _) = await ByAis(viewer);
                Dictionary<UUID, OSDMap> items = await ByFetch(viewer, folders.Keys);
                Assert.That(items.Count, Is.EqualTo(ShippedItems));
                Assert.That(items[new UUID("00000000-0000-2222-4444-100000001000")]["asset_id"].AsUUID(), Is.EqualTo(new UUID("00000000-0000-2222-3333-100000001000")));
            }
        }

        [Test]
        public async Task TheTwoPathsAgreeOnEveryItem()
        {
            ViewerAccount account = await World.CreateAccount();
            await using (ViewerSession viewer = await ViewerSession.LogIn(World, account))
            {
                var (folders, aisItems) = await ByAis(viewer);
                Dictionary<UUID, OSDMap> fetched = await ByFetch(viewer, folders.Keys);
                Assert.That(fetched.Keys.OrderBy(k => k), Is.EqualTo(aisItems.Keys.OrderBy(k => k)));
                foreach (KeyValuePair<UUID, OSDMap> pair in aisItems)
                {
                    OSDMap ais = pair.Value;
                    OSDMap fetch = fetched[pair.Key];
                    Assert.That(fetch["name"].AsString(), Is.EqualTo(ais["name"].AsString()), pair.Key.ToString());
                    Assert.That(fetch["asset_id"].AsUUID(), Is.EqualTo(ais["asset_id"].AsUUID()), pair.Key.ToString());
                    Assert.That(fetch["parent_id"].AsUUID(), Is.EqualTo(ais["parent_id"].AsUUID()), pair.Key.ToString());
                    Assert.That(((OSDMap)fetch["permissions"])["next_owner_mask"].AsInteger(), Is.EqualTo(((OSDMap)ais["permissions"])["next_owner_mask"].AsInteger()), pair.Key.ToString());
                    Assert.That(((OSDMap)fetch["permissions"])["base_mask"].AsInteger(), Is.EqualTo(((OSDMap)ais["permissions"])["base_mask"].AsInteger()), pair.Key.ToString());
                }
            }
        }

        [Test]
        public async Task TheTexturesFolderIsFetchedWithItsFiftyEightItemsInOneRequestByEachPath()
        {
            ViewerAccount account = await World.CreateAccount();
            await using (ViewerSession viewer = await ViewerSession.LogIn(World, account))
            {
                Dictionary<UUID, OSDMap> fetched = await ByFetch(viewer, new[] { TexturesFolder });
                Assert.That(fetched.Count, Is.EqualTo(58));

                Uri library = await viewer.Capability("LibraryAPIv3");
                LlsdResponse response = await ViewerSession.GetLlsd(new Uri(library + "/category/" + TexturesFolder + "/children?depth=0"));
                Assert.That(response.Status, Is.EqualTo(HttpStatusCode.OK), response.Raw);
                Assert.That(((OSDMap)((OSDMap)((OSDMap)response.Body)["_embedded"])["items"]).Count, Is.EqualTo(58));
            }
        }

        private static void AssertTextures(Dictionary<UUID, OSDMap> items)
        {
            OSDMap tile = items[new UUID("00000000-0000-2222-4444-100000001000")];
            Assert.That(tile["name"].AsString(), Is.EqualTo("4-tile2"));
            Assert.That(tile["type"].AsInteger(), Is.EqualTo((int)AssetType.Texture));
            Assert.That(tile["asset_id"].AsUUID(), Is.EqualTo(new UUID("00000000-0000-2222-3333-100000001000")));
            Assert.That(tile["parent_id"].AsUUID(), Is.EqualTo(TexturesFolder));
        }
    }
}

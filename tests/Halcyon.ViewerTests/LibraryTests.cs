using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using LibreMetaverse;
using LibreMetaverse.Packets;
using LibreMetaverse.StructuredData;
using MySqlConnector;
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
        /// <summary>Second Life's library owner (Firestorm's ALEXANDRIA_LINDEN_ID): the owner Halcyon's library has since ADR inventory/0005.</summary>
        private static readonly UUID LibraryOwner = new UUID("ba2a564a-f0f1-4b82-9c61-b7520bfcd09f");

        /// <summary>The id the library had before: it must not appear on anything the library serves.</summary>
        private static readonly UUID LegacyLibraryOwner = new UUID("11111111-1111-0000-0000-000100bba000");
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

        // ---- Firestorm asks the agent's own capability for the library (handoff brief 59 review) ----
        // Its AIS fetch picks LibraryAPIv3 only for a folder owned by Second Life's library owner; this library has another owner, so
        // the viewer GETs InventoryAPIv3 category/<library folder>/children?depth=0 for each library folder of the login skeleton.
        // Answered 404, the viewer gave the folder version 0 and left it empty: "Library: folders but no items".

        private static List<Hashtable> SkeletonLibrary(ViewerSession viewer)
        {
            return ((ArrayList)viewer.LoginResponse["inventory-skel-lib"]).Cast<Hashtable>().ToList();
        }

        [Test]
        public async Task EveryLibraryFolderOfTheLoginSkeletonIsFetchedByTheInventoryCapabilityAsFirestormAsksForIt()
        {
            ViewerAccount account = await World.CreateAccount();
            await using (ViewerSession viewer = await ViewerSession.LogIn(World, account))
            {
                Uri inventory = await viewer.Capability("InventoryAPIv3");
                Assert.That(inventory, Is.Not.Null);
                List<Hashtable> skeleton = SkeletonLibrary(viewer);
                Assert.That(skeleton.Count, Is.EqualTo(ShippedFolders + 1));

                int items = 0;
                foreach (Hashtable folder in skeleton)
                {
                    UUID id = new UUID((string)folder["folder_id"]);
                    LlsdResponse response = await ViewerSession.GetLlsd(new Uri(inventory + "/category/" + id + "/children?depth=0"));
                    Assert.That(response.Status, Is.EqualTo(HttpStatusCode.OK), folder["name"] + ": " + response.Raw);
                    OSDMap answer = (OSDMap)response.Body;
                    Assert.That(answer["category_id"].AsUUID(), Is.EqualTo(id));
                    Assert.That(answer["agent_id"].AsUUID(), Is.EqualTo(LibraryOwner), "the library's owner, so the viewer files it as the library");
                    Assert.That(answer["version"].AsInteger(), Is.EqualTo(Convert.ToInt32(folder["version"])), "the version the login skeleton gave: the viewer's cache stays valid");
                    items += ((OSDMap)((OSDMap)answer["_embedded"])["items"]).Count;
                }
                Assert.That(items, Is.EqualTo(ShippedItems));
            }
        }

        [Test]
        public async Task TheTexturesFolderAndTheRootAndTheViewersRecursiveRequestArriveByTheInventoryCapability()
        {
            ViewerAccount account = await World.CreateAccount();
            await using (ViewerSession viewer = await ViewerSession.LogIn(World, account))
            {
                Uri inventory = await viewer.Capability("InventoryAPIv3");

                LlsdResponse textures = await ViewerSession.GetLlsd(new Uri(inventory + "/category/" + TexturesFolder + "/children?depth=0"));
                Assert.That(((OSDMap)((OSDMap)((OSDMap)textures.Body)["_embedded"])["items"]).Count, Is.EqualTo(58));

                LlsdResponse recursive = await ViewerSession.GetLlsd(new Uri(inventory + "/category/" + LibraryRoot + "/children?depth=50"));
                Assert.That(recursive.Status, Is.EqualTo(HttpStatusCode.OK), recursive.Raw);
                Dictionary<UUID, OSDMap> folders = new Dictionary<UUID, OSDMap>();
                Dictionary<UUID, OSDMap> items = new Dictionary<UUID, OSDMap>();
                Collect((OSDMap)recursive.Body, folders, items);
                Assert.That(folders.Count, Is.EqualTo(ShippedFolders + 1));
                Assert.That(items.Count, Is.EqualTo(ShippedItems));

                // one item by id, as FetchItem asks
                UUID tile = new UUID("00000000-0000-2222-4444-100000001000");
                LlsdResponse item = await ViewerSession.GetLlsd(new Uri(inventory + "/item/" + tile));
                Assert.That(item.Status, Is.EqualTo(HttpStatusCode.OK), item.Raw);
                Assert.That(((OSDMap)item.Body)["name"].AsString(), Is.EqualTo("4-tile2"));
            }
        }

        [Test]
        public async Task TheLibraryStaysReadOnlyAndAnotherAgentsFoldersStayHiddenThroughTheInventoryCapability()
        {
            ViewerAccount account = await World.CreateAccount();
            ViewerAccount other = await World.CreateAccount();
            await using (ViewerSession viewer = await ViewerSession.LogIn(World, account))
            await using (ViewerSession stranger = await ViewerSession.LogIn(World, other))
            {
                Uri inventory = await viewer.Capability("InventoryAPIv3");
                Assert.That((await ViewerSession.SendLlsd(HttpMethod.Delete, new Uri(inventory + "/category/" + TexturesFolder))).Status, Is.EqualTo(HttpStatusCode.Forbidden));
                Assert.That((await ViewerSession.SendLlsd(HttpMethod.Delete, new Uri(inventory + "/category/" + TexturesFolder + "/children"))).Status, Is.EqualTo(HttpStatusCode.Forbidden));
                Assert.That((await ViewerSession.SendLlsd(new HttpMethod("PATCH"), new Uri(inventory + "/category/" + TexturesFolder), new OSDMap { ["name"] = OSD.FromString("x") })).Status, Is.EqualTo(HttpStatusCode.Forbidden));
                Assert.That((await ViewerSession.SendLlsd(new HttpMethod("PATCH"), new Uri(inventory + "/item/00000000-0000-2222-4444-100000001000"), new OSDMap { ["name"] = OSD.FromString("x") })).Status, Is.EqualTo(HttpStatusCode.Forbidden));
                Assert.That((await ViewerSession.GetLlsd(new Uri(inventory + "/category/" + UUID.Random() + "/children?depth=0"))).Status, Is.EqualTo(HttpStatusCode.NotFound));

                // the texture folder still has all 58
                LlsdResponse textures = await ViewerSession.GetLlsd(new Uri(inventory + "/category/" + TexturesFolder + "/children?depth=0"));
                Assert.That(((OSDMap)((OSDMap)((OSDMap)textures.Body)["_embedded"])["items"]).Count, Is.EqualTo(58));

                // another agent's folder id is not served on this agent's capability
                UUID strangersRoot = new UUID((string)((Hashtable)((ArrayList)stranger.LoginResponse["inventory-root"])[0])["folder_id"]);
                Assert.That(strangersRoot, Is.Not.EqualTo(UUID.Zero));
                Assert.That((await ViewerSession.GetLlsd(new Uri(inventory + "/category/" + strangersRoot + "/children?depth=1"))).Status, Is.EqualTo(HttpStatusCode.NotFound));
                Assert.That((await ViewerSession.GetLlsd(new Uri(await stranger.Capability("InventoryAPIv3") + "/category/" + strangersRoot + "/children?depth=0"))).Status, Is.EqualTo(HttpStatusCode.OK), "its own owner reads it");
            }
        }

        [Test]
        public async Task TheLoginSkeletonsLibraryIsAsItWas()
        {
            ViewerAccount account = await World.CreateAccount();
            await using (ViewerSession viewer = await ViewerSession.LogIn(World, account))
            {
                ArrayList libRoot = (ArrayList)viewer.LoginResponse["inventory-lib-root"];
                Assert.That(libRoot.Count, Is.EqualTo(1));
                Assert.That(new UUID((string)((Hashtable)libRoot[0])["folder_id"]), Is.EqualTo(LibraryRoot));
                ArrayList libOwner = (ArrayList)viewer.LoginResponse["inventory-lib-owner"];
                Assert.That(new UUID((string)((Hashtable)libOwner[0])["agent_id"]), Is.EqualTo(LibraryOwner));

                List<Hashtable> skeleton = SkeletonLibrary(viewer);
                Assert.That(skeleton.Count, Is.EqualTo(ShippedFolders + 1));
                Assert.That(skeleton.Select(f => new UUID((string)f["folder_id"])), Does.Contain(LibraryRoot));
                Assert.That(skeleton.All(f => Convert.ToInt32(f["version"]) > 1), Is.True, "every folder's version is a hash of what it holds");
            }
        }

        // ---- the library's owner is Second Life's (ADR inventory/0005) ----

        private static void AssertLibraryOwned(IEnumerable<OSDMap> folders, IEnumerable<OSDMap> items, string path)
        {
            Assert.That(folders.Select(f => f["agent_id"].AsUUID()), Has.All.EqualTo(LibraryOwner), path + ": every folder's owner");
            foreach (OSDMap item in items)
            {
                OSDMap permissions = (OSDMap)item["permissions"];
                Assert.That(permissions["owner_id"].AsUUID(), Is.EqualTo(LibraryOwner), path + ": the owner of " + item["name"].AsString());
                Assert.That(permissions["creator_id"].AsUUID(), Is.EqualTo(LibraryOwner), path + ": the creator of " + item["name"].AsString());
            }
        }

        private static string ArrayListText(object value)
        {
            return string.Join(" ", ((ArrayList)value).Cast<Hashtable>().SelectMany(h => h.Values.Cast<object>().Select(v => Convert.ToString(v))));
        }

        [Test]
        public async Task TheLoginResponseNamesSecondLifesLibraryOwnerAndNoFolderOrItemKeepsTheOldOneOnAnyPath()
        {
            ViewerAccount account = await World.CreateAccount();
            await using (ViewerSession viewer = await ViewerSession.LogIn(World, account))
            {
                ArrayList libOwner = (ArrayList)viewer.LoginResponse["inventory-lib-owner"];
                Assert.That(new UUID((string)((Hashtable)libOwner[0])["agent_id"]), Is.EqualTo(new UUID("ba2a564a-f0f1-4b82-9c61-b7520bfcd09f")));

                // The library capability.
                var (folders, items) = await ByAis(viewer);
                Assert.That(items.Count, Is.EqualTo(ShippedItems));
                AssertLibraryOwned(folders.Values, items.Values, "LibraryAPIv3");

                // The agent's own capability, which answers the library for a viewer that asks it.
                Uri inventory = await viewer.Capability("InventoryAPIv3");
                LlsdResponse recursive = await ViewerSession.GetLlsd(new Uri(inventory + "/category/" + LibraryRoot + "/children?depth=50"));
                Assert.That(recursive.Status, Is.EqualTo(HttpStatusCode.OK), recursive.Raw);
                Dictionary<UUID, OSDMap> byInventory = new Dictionary<UUID, OSDMap>();
                Dictionary<UUID, OSDMap> byInventoryItems = new Dictionary<UUID, OSDMap>();
                Collect((OSDMap)recursive.Body, byInventory, byInventoryItems);
                Assert.That(byInventoryItems.Count, Is.EqualTo(ShippedItems));
                AssertLibraryOwned(byInventory.Values, byInventoryItems.Values, "InventoryAPIv3");

                // The legacy fetch, asked with the owner the login gave.
                Dictionary<UUID, OSDMap> fetched = await ByFetch(viewer, folders.Keys);
                foreach (OSDMap item in fetched.Values)
                {
                    Assert.That(((OSDMap)item["permissions"])["owner_id"].AsUUID(), Is.EqualTo(LibraryOwner), "FetchLibDescendents2: " + item["name"].AsString());
                    Assert.That(((OSDMap)item["permissions"])["creator_id"].AsUUID(), Is.EqualTo(LibraryOwner));
                }

                // Nothing carries the old id anywhere in what a viewer reads. (The login skeleton's library folders have no owner field, so only the login's owner is checked there.)
                Assert.That(ArrayListText(viewer.LoginResponse["inventory-lib-owner"]), Does.Not.Contain(LegacyLibraryOwner.ToString()));
                Assert.That(recursive.Raw, Does.Not.Contain(LegacyLibraryOwner.ToString()));
            }
        }

        /// <summary>The library item's masks and the agent's stored copy of it, by the UDP copy a viewer sends for a drag out of the library.</summary>
        [Test]
        public async Task ALibraryItemCopiedToTheAgentIsTheAgentsKeepsTheLibrarysCreatorAndHoldsNoMoreRightsThanTheItem()
        {
            UUID itemId = new UUID("00000000-0000-2222-4444-100000001000");
            ViewerAccount account = await World.CreateAccount();
            await using (ViewerSession viewer = await ViewerSession.LogIn(World, account))
            {
                Uri inventory = await viewer.Capability("InventoryAPIv3");
                LlsdResponse source = await ViewerSession.GetLlsd(new Uri(inventory + "/item/" + itemId));
                Assert.That(source.Status, Is.EqualTo(HttpStatusCode.OK), source.Raw);
                uint sourceBase = (uint)((OSDMap)((OSDMap)source.Body)["permissions"])["base_mask"].AsInteger();

                string folder;
                using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
                {
                    connection.Open();
                    using (MySqlCommand command = new MySqlCommand("SELECT folderID FROM inventoryfolders WHERE agentID = @a AND type = 6", connection))
                    {
                        command.Parameters.AddWithValue("@a", account.Id.ToString());
                        folder = Convert.ToString(command.ExecuteScalar());
                    }
                }

                viewer.Client.Network.SendPacket(new CopyInventoryItemPacket
                {
                    AgentData = new CopyInventoryItemPacket.AgentDataBlock { AgentID = viewer.Client.Self.AgentID, SessionID = viewer.Client.Self.SessionID },
                    InventoryData = new[]
                    {
                        new CopyInventoryItemPacket.InventoryDataBlock
                        {
                            CallbackID = 0, OldAgentID = LibraryOwner, OldItemID = itemId, NewFolderID = new UUID(folder), NewName = Utils.StringToBytes("library copy"),
                        },
                    },
                });

                (string Owner, string Creator, uint[] Masks)? copy = null;
                DateTime deadline = DateTime.UtcNow + TimeSpan.FromSeconds(20);
                while (copy == null)
                {
                    Assert.That(DateTime.UtcNow, Is.LessThan(deadline), "Waited for the copy of the library item.\n" + World.Logs());
                    using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
                    {
                        connection.Open();
                        using (MySqlCommand command = new MySqlCommand(
                            "SELECT avatarID, creatorID, inventoryBasePermissions, inventoryCurrentPermissions, inventoryNextPermissions, inventoryEveryOnePermissions, inventoryGroupPermissions " +
                            "FROM inventoryitems WHERE avatarID = @a AND inventoryName = 'library copy'", connection))
                        {
                            command.Parameters.AddWithValue("@a", account.Id.ToString());
                            using (MySqlDataReader reader = command.ExecuteReader())
                            {
                                if (reader.Read())
                                    copy = (Convert.ToString(reader.GetValue(0)), Convert.ToString(reader.GetValue(1)), Enumerable.Range(2, 5).Select(i => Convert.ToUInt32(reader.GetValue(i))).ToArray());
                            }
                        }
                    }
                    if (copy == null)
                        await Task.Delay(100);
                }

                Assert.That(copy.Value.Owner, Is.EqualTo(account.Id.ToString()), "the copy is the agent's");
                Assert.That(copy.Value.Creator, Is.EqualTo(LibraryOwner.ToString()), "the library's creator is kept");
                foreach (uint mask in copy.Value.Masks)
                    Assert.That(mask & ~sourceBase, Is.EqualTo(0u), "no right the library item's own base does not hold");
                uint modifyCopyTransfer = (uint)(PermissionMask.Copy | PermissionMask.Modify | PermissionMask.Transfer);
                Assert.That(copy.Value.Masks[1] & modifyCopyTransfer, Is.EqualTo(modifyCopyTransfer), "a library texture is a full-rights item to its next owner");
            }
        }

        /// <summary>What a viewer asks for a creator or owner it does not know: the name service answers the library's owner, and the id an older copy still names.</summary>
        [Test]
        public async Task ANameRequestForTheLibraryOwnerAndForTheLegacyIdIsAnsweredWithTheLibrarysName()
        {
            ViewerAccount account = await World.CreateAccount();
            await using (ViewerSession viewer = await ViewerSession.LogIn(World, account))
            {
                System.Collections.Concurrent.ConcurrentDictionary<UUID, string> names = new System.Collections.Concurrent.ConcurrentDictionary<UUID, string>();
                viewer.Client.Network.RegisterCallback(PacketType.UUIDNameReply, (s, e) =>
                {
                    foreach (UUIDNameReplyPacket.UUIDNameBlockBlock block in ((UUIDNameReplyPacket)e.Packet).UUIDNameBlock)
                        names[block.ID] = Utils.BytesToString(block.FirstName) + " " + Utils.BytesToString(block.LastName);
                });

                viewer.Client.Network.SendPacket(new UUIDNameRequestPacket
                {
                    UUIDNameBlock = new[]
                    {
                        new UUIDNameRequestPacket.UUIDNameBlockBlock { ID = LibraryOwner },
                        new UUIDNameRequestPacket.UUIDNameBlockBlock { ID = LegacyLibraryOwner },
                    },
                });

                DateTime deadline = DateTime.UtcNow + TimeSpan.FromSeconds(20);
                while (names.Count < 2)
                {
                    Assert.That(DateTime.UtcNow, Is.LessThan(deadline), "Waited for the name replies.\n" + World.Logs());
                    await Task.Delay(100);
                }

                Assert.That(names[LibraryOwner], Is.EqualTo("Mr Halcyon"));
                Assert.That(names[LegacyLibraryOwner], Is.EqualTo("Mr Halcyon"));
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

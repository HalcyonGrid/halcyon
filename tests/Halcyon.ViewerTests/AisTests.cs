/*
 * Copyright (c) InWorldz Halcyon Developers
 * All rights reserved.
 *
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 *     * Redistributions of source code must retain the above copyright
 *       notice, this list of conditions and the following disclaimer.
 *     * Redistributions in binary form must reproduce the above copyright
 *       notice, this list of conditions and the following disclaimer in the
 *       documentation and/or other materials provided with the distribution.
 *     * Neither the name of the owner nor the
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
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using LibreMetaverse;
using LibreMetaverse.Packets;
using LibreMetaverse.StructuredData;
using MySqlConnector;
using NUnit.Framework;
using Halcyon.Framework;

namespace Halcyon.IntegrationTests.Viewer
{
    /// <summary>
    /// AISv3 end to end (ADR inventory/0002): a LibreMetaverse client logged in to a region that
    /// hands out the inventory service's URLs, against MySQL. Requests go through LibreMetaverse's AIS client where it has
    /// one, and as raw LLSD where the test needs the response. The region keeps writing over UDP (moves, creates), so
    /// several tests check that what AIS reports and what the region does agree on folder versions.
    /// </summary>
    [TestFixture]
    public class AisTests
    {
        private static readonly HttpClient s_http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };

        private static ViewerWorld World { get { return ViewerWorld.Current; } }

        // ---- the store, read directly ----

        private static MySqlConnection Open()
        {
            MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString);
            connection.Open();
            return connection;
        }

        private static object Scalar(string sql, params (string Name, object Value)[] parameters)
        {
            using (MySqlConnection connection = Open())
            using (MySqlCommand command = new MySqlCommand(sql, connection))
            {
                foreach ((string name, object value) in parameters)
                    command.Parameters.AddWithValue(name, value);
                return command.ExecuteScalar();
            }
        }

        private static UUID FolderOfType(ViewerAccount account, FolderType type)
        {
            return new UUID(Convert.ToString(Scalar("SELECT folderID FROM inventoryfolders WHERE agentID = @a AND type = @t", ("@a", account.Id.ToString()), ("@t", (int)type))));
        }

        private static int VersionOf(UUID folder)
        {
            return Convert.ToInt32(Scalar("SELECT version FROM inventoryfolders WHERE folderID = @f", ("@f", folder.ToString())));
        }

        private static UUID? ParentOf(UUID folder)
        {
            object parent = Scalar("SELECT parentFolderID FROM inventoryfolders WHERE folderID = @f", ("@f", folder.ToString()));
            return parent == null ? (UUID?)null : new UUID(Convert.ToString(parent));
        }

        private static string NameOf(UUID folder)
        {
            return Convert.ToString(Scalar("SELECT folderName FROM inventoryfolders WHERE folderID = @f", ("@f", folder.ToString())));
        }

        private static long CountIn(UUID folder)
        {
            return Convert.ToInt64(Scalar("SELECT COUNT(*) FROM inventoryitems WHERE parentFolderID = @f", ("@f", folder.ToString())));
        }

        private static UUID ItemFolder(UUID item)
        {
            return new UUID(Convert.ToString(Scalar("SELECT parentFolderID FROM inventoryitems WHERE inventoryID = @i", ("@i", item.ToString()))));
        }

        /// <summary>Puts an item in a folder of the account directly in the database, and returns its ID.</summary>
        private static UUID SeedItem(ViewerAccount owner, UUID folder, string name, AssetType type = AssetType.Clothing, InventoryType invType = InventoryType.Wearable)
        {
            UUID item = UUID.Random();
            using (MySqlConnection connection = Open())
            using (MySqlCommand command = new MySqlCommand(
                "INSERT INTO inventoryitems (assetID, assetType, inventoryName, inventoryDescription, inventoryNextPermissions, inventoryCurrentPermissions, invType, creatorID, " +
                "inventoryBasePermissions, inventoryEveryOnePermissions, creationDate, inventoryID, avatarID, parentFolderID, inventoryGroupPermissions, flags) " +
                "VALUES (@asset, @type, @name, '', 2147483647, 2147483647, @inv, @owner, 2147483647, 0, 1, @item, @owner, @folder, 0, 0)", connection))
            {
                command.Parameters.AddWithValue("@asset", UUID.Random().ToString());
                command.Parameters.AddWithValue("@type", (int)type);
                command.Parameters.AddWithValue("@inv", (int)invType);
                command.Parameters.AddWithValue("@name", name);
                command.Parameters.AddWithValue("@owner", owner.Id.ToString());
                command.Parameters.AddWithValue("@item", item.ToString());
                command.Parameters.AddWithValue("@folder", folder.ToString());
                command.ExecuteNonQuery();
            }
            return item;
        }

        private static async Task WaitFor(Func<bool> condition, string what)
        {
            DateTime deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30);
            while (!condition())
            {
                Assert.That(DateTime.UtcNow, Is.LessThan(deadline), "Waited for " + what + ".\n" + World.Logs());
                await Task.Delay(100);
            }
        }

        // ---- AIS, raw ----

        private static async Task<LlsdResponse> Ais(string method, Uri capability, string path, OSD body = null, string destination = null)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(new HttpMethod(method), capability + path))
            {
                if (body != null)
                    request.Content = new StringContent(OSDParser.SerializeLLSDXmlString(body), Encoding.UTF8, "application/llsd+xml");
                if (destination != null)
                    request.Headers.TryAddWithoutValidation("Destination", destination);
                using (HttpResponseMessage response = await s_http.SendAsync(request))
                    return new LlsdResponse(response.StatusCode, response.Content.Headers.ContentType?.MediaType, await response.Content.ReadAsByteArrayAsync());
            }
        }

        private static OSDMap Ok(LlsdResponse response)
        {
            Assert.That(response.Status, Is.EqualTo(HttpStatusCode.OK), response.Raw + "\n" + World.Logs());
            return (OSDMap)response.Body;
        }

        private static OSDMap NewFolder(string name, FolderType type = FolderType.None)
        {
            return new OSDMap { ["categories"] = new OSDArray { new OSDMap { ["name"] = OSD.FromString(name), ["type_default"] = OSD.FromInteger((int)type) } } };
        }

        private static async Task<UUID> CreateFolder(Uri ais, UUID parent, string name, FolderType type = FolderType.None)
        {
            OSDMap created = Ok(await Ais("POST", ais, "/category/" + parent + "?tid=" + UUID.Random(), NewFolder(name, type)));
            return ((OSDArray)created["_created_categories"])[0].AsUUID();
        }

        private static OSDMap Link(UUID target, AssetType type, InventoryType invType, string name)
        {
            return new OSDMap
            {
                ["linked_id"] = OSD.FromUUID(target), ["type"] = OSD.FromInteger((int)type), ["inv_type"] = OSD.FromInteger((int)invType),
                ["name"] = OSD.FromString(name), ["desc"] = OSD.FromString(""),
            };
        }

        private static UUID Root(ViewerSession viewer)
        {
            Hashtable root = (Hashtable)((ArrayList)viewer.LoginResponse["inventory-root"])[0];
            return new UUID((string)root["folder_id"]);
        }

        /// <summary>Every folder in a fetched tree, with the version AIS gave it, walking <c>_embedded.categories</c>.</summary>
        private static void Collect(OSDMap category, Dictionary<UUID, int> versions, ref int items)
        {
            versions[category["category_id"].AsUUID()] = category["version"].AsInteger();
            if (!category.ContainsKey("_embedded"))
                return;
            OSDMap embedded = (OSDMap)category["_embedded"];
            items += ((OSDMap)embedded["items"]).Count + ((OSDMap)embedded["links"]).Count;
            foreach (KeyValuePair<string, OSD> child in (OSDMap)embedded["categories"])
                Collect((OSDMap)child.Value, versions, ref items);
        }

        // ---- the tests ----

        [Test]
        public async Task TheRegionOffersAisAndLibreMetaverseUsesIt()
        {
            ViewerAccount account = await World.CreateAccount();
            await using (ViewerSession viewer = await ViewerSession.LogIn(World, account))
            {
                IDictionary<string, Uri> caps = await viewer.Capabilities("InventoryAPIv3", "LibraryAPIv3", "FetchInventoryDescendents2");
                Assert.That(caps["InventoryAPIv3"].ToString(), Does.StartWith(World.InventoryPublicUrl + "/CAPS/INV/"));
                Assert.That(caps["InventoryAPIv3"].ToString(), Does.EndWith("/InventoryAPIv3"));
                Assert.That(caps["LibraryAPIv3"].ToString(), Does.EndWith("/LibraryAPIv3"));
                Assert.That(caps["InventoryAPIv3"].Segments[3], Is.EqualTo(caps["FetchInventoryDescendents2"].Segments[3]), "one capability ID for all");
                // The client's own seed request runs beside this test's: its answer may still be on the way.
                await WaitFor(() => viewer.Client.AisClient.IsAvailable, "the answer to LibreMetaverse's seed request, which asks for it");
            }
        }

        [Test]
        public async Task ADeepFetchOfTheWholeInventoryAgreesWithTheStore()
        {
            ViewerAccount account = await World.CreateAccount();
            await using (ViewerSession viewer = await ViewerSession.LogIn(World, account))
            {
                Uri ais = await viewer.Capability("InventoryAPIv3");
                UUID objects = FolderOfType(account, FolderType.Object);
                UUID a = await CreateFolder(ais, objects, "A");
                UUID b = await CreateFolder(ais, a, "B");
                UUID c = await CreateFolder(ais, b, "C");
                SeedItem(account, c, "deep shirt");

                OSDMap tree = Ok(await Ais("GET", ais, "/category/" + Root(viewer) + "/children?depth=50"));
                Dictionary<UUID, int> versions = new Dictionary<UUID, int>();
                int items = 0;
                Collect(tree, versions, ref items);

                Assert.That(versions.Count, Is.EqualTo(21 + 1 + 3), "the skeleton's 21 folders, the default outfit's folder in My Outfits and the three made here");
                Assert.That(items, Is.EqualTo(1 + 18), "the one made here and the default outfit's six wearables and twelve links");
                foreach (KeyValuePair<UUID, int> version in versions)
                    Assert.That(version.Value, Is.EqualTo(VersionOf(version.Key)), "the version of " + version.Key + " as stored");

                // LibreMetaverse's client reads the same response.
                var (success, folders, _, _) = await viewer.Client.AisClient.GetCategoryChildrenAsync(objects.ToString(), 0, false);
                Assert.That(success, Is.True);
                Assert.That(folders.Select(f => f.UUID), Does.Contain(a));
            }
        }

        [Test]
        public async Task FoldersCreatedRenamedMovedAndRemovedThroughAisAreStoredAndVersioned()
        {
            ViewerAccount account = await World.CreateAccount();
            await using (ViewerSession viewer = await ViewerSession.LogIn(World, account))
            {
                Uri ais = await viewer.Capability("InventoryAPIv3");
                UUID objects = FolderOfType(account, FolderType.Object);
                UUID clothing = FolderOfType(account, FolderType.Clothing);
                int objectsBefore = VersionOf(objects);
                int clothingBefore = VersionOf(clothing);

                UUID folder = await CreateFolder(ais, objects, "New Folder");
                Assert.That(ParentOf(folder), Is.EqualTo(objects));
                Assert.That(VersionOf(objects), Is.EqualTo(objectsBefore + 1));

                Assert.That(await viewer.Client.AisClient.UpdateCategoryAsync(folder, new OSDMap { ["name"] = OSD.FromString("Renamed") }), Is.True);
                Assert.That(NameOf(folder), Is.EqualTo("Renamed"), "a folder created in AIS, then renamed");

                Assert.That(await viewer.Client.AisClient.MoveCategoryAsync(folder, clothing), Is.True);
                Assert.That(ParentOf(folder), Is.EqualTo(clothing));
                Assert.That(VersionOf(objects), Is.EqualTo(objectsBefore + 2), "the folder it left");
                Assert.That(VersionOf(clothing), Is.EqualTo(clothingBefore + 1), "the folder it entered");

                Assert.That(await viewer.Client.AisClient.RemoveCategoryAsync(folder), Is.True);
                Assert.That(ParentOf(folder), Is.Null);
                Assert.That((await Ais("DELETE", ais, "/category/" + folder)).Status, Is.EqualTo(HttpStatusCode.Gone));

                // The rules hold through AIS: the root and a system folder stay.
                Assert.That((await Ais("DELETE", ais, "/category/" + Root(viewer))).Status, Is.EqualTo(HttpStatusCode.Forbidden));
                Assert.That((await Ais("DELETE", ais, "/category/" + clothing)).Status, Is.EqualTo(HttpStatusCode.Forbidden));
                Assert.That(ParentOf(clothing), Is.EqualTo(Root(viewer)));
            }
        }

        [Test]
        public async Task WearingAndTakingOffChangeTheCurrentOutfitFolderVersion()
        {
            ViewerAccount account = await World.CreateAccount();
            await using (ViewerSession viewer = await ViewerSession.LogIn(World, account))
            {
                Uri ais = await viewer.Capability("InventoryAPIv3");
                UUID cof = FolderOfType(account, FolderType.CurrentOutfit);
                UUID shirt = SeedItem(account, FolderOfType(account, FolderType.Clothing), "shirt");
                int before = VersionOf(cof);
                long linksBefore = CountIn(cof);    // the default outfit's links: a new account wears it

                InventoryItem link = await viewer.Client.Inventory.CreateLinkAsync(cof, shirt, "shirt", "", InventoryType.Wearable, UUID.Random());
                Assert.That(link, Is.Not.Null, "LibreMetaverse created the link through AIS\n" + World.Logs());
                Assert.That(VersionOf(cof), Is.EqualTo(before + 1));

                OSDMap fetched = Ok(await Ais("GET", ais, "/category/current/links"));
                Assert.That(fetched["category_id"].AsUUID(), Is.EqualTo(cof));
                Assert.That(fetched["version"].AsInteger(), Is.EqualTo(before + 1));
                OSDMap linkMap = (OSDMap)((OSDMap)((OSDMap)fetched["_embedded"])["links"])[link.UUID.ToString()];
                Assert.That(((OSDMap)((OSDMap)linkMap["_embedded"])["item"])["item_id"].AsUUID(), Is.EqualTo(shirt));

                Assert.That(await viewer.Client.AisClient.RemoveItemAsync(link.UUID), Is.True);
                Assert.That(VersionOf(cof), Is.EqualTo(before + 2));
                Assert.That(CountIn(cof), Is.EqualTo(linksBefore));
            }
        }

        [Test]
        public async Task SavingAnOutfitLeavesTheOtherOutfitsIntact()
        {
            // #153. Firestorm saves an outfit as a new folder under My Outfits (AIS create) and links to what is worn in it,
            // having replaced the current outfit's links (AIS slam).
            ViewerAccount account = await World.CreateAccount();
            await using (ViewerSession viewer = await ViewerSession.LogIn(World, account))
            {
                Uri ais = await viewer.Capability("InventoryAPIv3");
                UUID myOutfits = FolderOfType(account, FolderType.MyOutfits);
                UUID clothing = FolderOfType(account, FolderType.Clothing);
                UUID cof = FolderOfType(account, FolderType.CurrentOutfit);
                UUID shirt = SeedItem(account, clothing, "shirt");
                UUID pants = SeedItem(account, clothing, "pants");

                List<UUID> outfits = new List<UUID>();
                foreach ((string name, UUID item) in new[] { ("Work", shirt), ("Play", pants), ("Both", shirt) })
                {
                    Ok(await Ais("PUT", ais, "/category/" + cof + "/links?tid=" + UUID.Random(),
                        new OSDMap { ["links"] = new OSDArray { Link(item, AssetType.Link, InventoryType.Wearable, name) } }));
                    UUID outfit = await CreateFolder(ais, myOutfits, name, FolderType.Outfit);
                    Ok(await Ais("POST", ais, "/category/" + outfit + "?tid=" + UUID.Random(),
                        new OSDMap { ["links"] = new OSDArray { Link(item, AssetType.Link, InventoryType.Wearable, name) } }));
                    outfits.Add(outfit);
                }

                foreach (UUID outfit in outfits)
                {
                    Assert.That(ParentOf(outfit), Is.EqualTo(myOutfits));
                    Assert.That(CountIn(outfit), Is.EqualTo(1), "every outfit keeps its link");
                }
                Assert.That(CountIn(cof), Is.EqualTo(1), "the current outfit holds only the last outfit's links");
                Assert.That(ParentOf(Root(viewer)), Is.EqualTo(UUID.Zero), "the root is still the root");

                OSDMap fetched = Ok(await Ais("GET", ais, "/category/" + myOutfits + "/children?depth=1"));
                Assert.That(((OSDMap)((OSDMap)fetched["_embedded"])["categories"]).Count, Is.EqualTo(3 + 1), "the three saved here and the default outfit's folder");
            }
        }

        [Test]
        public async Task VersionsSeenThroughAisAgreeWithTheRegionsUdpMoves()
        {
            ViewerAccount account = await World.CreateAccount();
            await using (ViewerSession viewer = await ViewerSession.LogIn(World, account))
            {
                Uri ais = await viewer.Capability("InventoryAPIv3");
                UUID objects = FolderOfType(account, FolderType.Object);
                UUID clothing = FolderOfType(account, FolderType.Clothing);
                UUID folder = await CreateFolder(ais, objects, "travels");
                UUID item = SeedItem(account, objects, "parcel");

                int objectsBefore = Ok(await Ais("GET", ais, "/category/" + objects + "/children"))["version"].AsInteger();
                int clothingBefore = Ok(await Ais("GET", ais, "/category/" + clothing + "/children"))["version"].AsInteger();

                // Viewers move over UDP even with AIS offered; the region writes the same folders.
                viewer.Client.Network.SendPacket(new MoveInventoryFolderPacket
                {
                    AgentData = new MoveInventoryFolderPacket.AgentDataBlock { AgentID = viewer.Client.Self.AgentID, SessionID = viewer.Client.Self.SessionID, Stamp = false },
                    InventoryData = new[] { new MoveInventoryFolderPacket.InventoryDataBlock { FolderID = folder, ParentID = clothing } },
                });
                await WaitFor(() => ParentOf(folder) == clothing, "the region's folder move");

                viewer.Client.Network.SendPacket(new MoveInventoryItemPacket
                {
                    AgentData = new MoveInventoryItemPacket.AgentDataBlock { AgentID = viewer.Client.Self.AgentID, SessionID = viewer.Client.Self.SessionID, Stamp = false },
                    InventoryData = new[] { new MoveInventoryItemPacket.InventoryDataBlock { ItemID = item, FolderID = clothing, NewName = Utils.EmptyBytes } },
                });
                await WaitFor(() => ItemFolder(item) == clothing, "the region's item move");

                int objectsAfter = Ok(await Ais("GET", ais, "/category/" + objects + "/children"))["version"].AsInteger();
                int clothingAfter = Ok(await Ais("GET", ais, "/category/" + clothing + "/children"))["version"].AsInteger();
                Assert.That(objectsAfter, Is.EqualTo(objectsBefore + 2), "one for each thing that left, as the viewer counts");
                Assert.That(clothingAfter, Is.EqualTo(clothingBefore + 2), "one for each thing that came");
                Assert.That(objectsAfter, Is.EqualTo(VersionOf(objects)));
                Assert.That(clothingAfter, Is.EqualTo(VersionOf(clothing)));

                // And an AIS write after them reports the next version, not one the region already used.
                OSDMap created = Ok(await Ais("POST", ais, "/category/" + clothing, NewFolder("after")));
                Assert.That(((OSDMap)created["_updated_category_versions"])[clothing.ToString()].AsInteger(), Is.EqualTo(clothingAfter + 1));
            }
        }

        [Test]
        public async Task TwoWritersRaisingOneFolderAtOnceLoseNoIncrement()
        {
            ViewerAccount account = await World.CreateAccount();
            await using (ViewerSession viewer = await ViewerSession.LogIn(World, account))
            {
                Uri ais = await viewer.Capability("InventoryAPIv3");
                UUID objects = FolderOfType(account, FolderType.Object);
                int before = VersionOf(objects);
                const int each = 20;

                // The region creates folders from UDP while the service creates folders from AIS, in the same parent.
                List<UUID> udpFolders = Enumerable.Range(0, each).Select(_ => UUID.Random()).ToList();
                Task udp = Task.Run(() =>
                {
                    foreach (UUID id in udpFolders)
                    {
                        viewer.Client.Network.SendPacket(new CreateInventoryFolderPacket
                        {
                            AgentData = new CreateInventoryFolderPacket.AgentDataBlock { AgentID = viewer.Client.Self.AgentID, SessionID = viewer.Client.Self.SessionID },
                            FolderData = new CreateInventoryFolderPacket.FolderDataBlock { FolderID = id, ParentID = objects, Type = -1, Name = Utils.StringToBytes("udp " + id) },
                        });
                    }
                });
                Task<LlsdResponse>[] aisCreates = Enumerable.Range(0, each).Select(i => Ais("POST", ais, "/category/" + objects, NewFolder("ais " + i))).ToArray();
                await udp;
                LlsdResponse[] answers = await Task.WhenAll(aisCreates);

                List<int> reported = answers.Select(a => ((OSDMap)Ok(a)["_updated_category_versions"])[objects.ToString()].AsInteger()).ToList();
                Assert.That(reported.Distinct().Count(), Is.EqualTo(each), "every AIS create got a version of its own");
                await WaitFor(() => udpFolders.All(id => ParentOf(id) == objects), "the region's creates");

                Assert.That(VersionOf(objects), Is.EqualTo(before + 2 * each), "every create raised the folder once");
            }
        }

        [Test]
        public async Task CopyingALibraryFolderGivesTheAgentItsOwnCopies()
        {
            ViewerAccount account = await World.CreateAccount();
            await using (ViewerSession viewer = await ViewerSession.LogIn(World, account))
            {
                Uri library = await viewer.Capability("LibraryAPIv3");
                OSDMap root = Ok(await Ais("GET", library, "/category/root/children?depth=50"));
                OSDMap source = null;
                Stack<OSDMap> pending = new Stack<OSDMap>(new[] { root });
                while (pending.Count > 0 && source == null)
                {
                    OSDMap folder = pending.Pop();
                    if (!folder.ContainsKey("_embedded"))
                        continue;
                    OSDMap embedded = (OSDMap)folder["_embedded"];
                    if (folder != root && ((OSDMap)embedded["items"]).Count > 0)
                        source = folder;
                    foreach (KeyValuePair<string, OSD> child in (OSDMap)embedded["categories"])
                        pending.Push((OSDMap)child.Value);
                }
                Assert.That(source, Is.Not.Null, "the library has a folder with items");
                int libraryItems = ((OSDMap)((OSDMap)source["_embedded"])["items"]).Count;

                UUID clothing = FolderOfType(account, FolderType.Clothing);
                int before = VersionOf(clothing);
                Assert.That(await viewer.Client.AisClient.CopyLibraryCategoryAsync(source["category_id"].AsUUID(), clothing, false), Is.True, World.Logs());

                UUID copy = new UUID(Convert.ToString(Scalar("SELECT folderID FROM inventoryfolders WHERE parentFolderID = @p AND folderName = @n",
                    ("@p", clothing.ToString()), ("@n", source["name"].AsString()))));
                Assert.That(CountIn(copy), Is.EqualTo(libraryItems));
                Assert.That(Convert.ToInt64(Scalar("SELECT COUNT(*) FROM inventoryitems WHERE parentFolderID = @f AND avatarID = @a", ("@f", copy.ToString()), ("@a", account.Id.ToString()))),
                    Is.EqualTo(libraryItems), "the copies are the agent's");
                Assert.That(VersionOf(clothing), Is.EqualTo(before + 1));
            }
        }

        [Test]
        public async Task SavingAWearableThroughAisUsesTheUploadTheRegionStored()
        {
            ViewerAccount account = await World.CreateAccount();
            await using (ViewerSession viewer = await ViewerSession.LogIn(World, account))
            {
                Uri ais = await viewer.Capability("InventoryAPIv3");
                UUID shirt = SeedItem(account, FolderOfType(account, FolderType.Clothing), "shirt");

                // The wearable's new asset goes to the region over UDP; the item update names the upload (point 9).
                byte[] data = Encoding.UTF8.GetBytes("LLWearable version 22\nshirt\n\n\tpermissions 0\n\t{\n\t}\n\tsale_info\t0\n\t{\n\t}\ntype 4\nparameters 0\ntextures 0\n");
                UUID transaction = await viewer.Client.Assets.RequestUploadAsync(AssetType.Clothing, data, false, UUID.Random());

                OSDMap updated = Ok(await Ais("PATCH", ais, "/item/" + shirt, new OSDMap { ["hash_id"] = OSD.FromUUID(transaction) }));
                UUID expected = UUID.Combine(transaction, viewer.Client.Self.SecureSessionID);
                Assert.That(updated["asset_id"].AsUUID(), Is.EqualTo(expected));
                Assert.That(Convert.ToString(Scalar("SELECT assetID FROM inventoryitems WHERE inventoryID = @i", ("@i", shirt.ToString()))), Is.EqualTo(expected.ToString()));

                AssetBase stored = World.Assets.GetAsset(expected, AssetRequestInfo.InternalRequest());
                Assert.That(stored, Is.Not.Null, "the region stored the upload under the ID the service derived\n" + World.Logs());
                Assert.That(stored.Data, Is.EqualTo(data));
            }
        }

        [Test]
        public async Task AnAisCapabilityIsRefusedOnceTheAgentHasLoggedOut()
        {
            ViewerAccount account = await World.CreateAccount();
            Uri ais;
            UUID objects = UUID.Zero;
            await using (ViewerSession viewer = await ViewerSession.LogIn(World, account))
            {
                ais = await viewer.Capability("InventoryAPIv3");
                objects = FolderOfType(account, FolderType.Object);
                Ok(await Ais("GET", ais, "/category/" + objects + "/children"));
            }

            DateTime deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30);
            HttpStatusCode status;
            do
            {
                status = (await Ais("POST", ais, "/category/" + objects, NewFolder("after logout"))).Status;
                if (status == HttpStatusCode.NotFound)
                    break;
                await Task.Delay(250);
            }
            while (DateTime.UtcNow < deadline);

            Assert.That(status, Is.EqualTo(HttpStatusCode.NotFound), "the capability still works after logout\n" + World.Logs());
        }

        // ---- sharing an item to a group (the service reads osgroupmembership) ----

        private static async Task<UUID> MakeGroup(ViewerSession founder)
        {
            TaskCompletionSource<GroupCreatedReplyEventArgs> reply = new TaskCompletionSource<GroupCreatedReplyEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
            EventHandler<GroupCreatedReplyEventArgs> handler = (s, e) => reply.TrySetResult(e);
            founder.Client.Groups.GroupCreatedReply += handler;
            try
            {
                founder.Client.Groups.RequestCreateGroup(new Group { Name = "Ais group " + Guid.NewGuid().ToString("N").Substring(0, 12), Charter = "made by a viewer test", ShowInList = false });
                GroupCreatedReplyEventArgs created = await reply.Task.WaitAsync(TimeSpan.FromSeconds(40));
                Assert.That(created.Success, Is.True, "creating a group: " + created.Message + "\n" + World.Logs());
                return created.GroupID;
            }
            finally
            {
                founder.Client.Groups.GroupCreatedReply -= handler;
            }
        }

        private static string StoredGroupOf(UUID item)
        {
            return Convert.ToString(Scalar("SELECT groupID FROM inventoryitems WHERE inventoryID = @i", ("@i", item.ToString())));
        }

        private static OSDMap ShareTo(UUID group, bool owned = false)
        {
            return new OSDMap { ["permissions"] = new OSDMap { ["group_id"] = OSD.FromUUID(group), ["is_owner_group"] = OSD.FromBoolean(owned) } };
        }

        [Test]
        public async Task AnItemIsSharedOnlyToAGroupTheAgentIsInWhicheverCopyAnswersAndARemovedMemberIsRefusedAtOnce()
        {
            ViewerAccount alice = await World.CreateAccount();
            ViewerAccount bob = await World.CreateAccount();
            await using (ViewerSession aliceViewer = await ViewerSession.LogIn(World, alice))
            await using (ViewerSession bobViewer = await ViewerSession.LogIn(World, bob))
            {
                UUID aliceGroup = await MakeGroup(aliceViewer);   // made through the groups module: Alice is in it
                UUID bobGroup = await MakeGroup(bobViewer);       // Alice is not in this one
                Assert.That(Convert.ToInt64(Scalar("SELECT COUNT(*) FROM osgroupmembership WHERE GroupID = @g AND AgentID = @a", ("@g", aliceGroup.ToString()), ("@a", alice.Id.ToString()))), Is.EqualTo(1));

                Uri ais = await aliceViewer.Capability("InventoryAPIv3");
                UUID clothing = FolderOfType(alice, FolderType.Clothing);
                // The harness puts two copies of the service behind a round-robin proxy: four requests reach each of them at least once.
                UUID[] items = Enumerable.Range(0, 4).Select(i => SeedItem(alice, clothing, "shared " + i)).ToArray();

                // As a member: takes, on every copy.
                foreach (UUID item in items)
                {
                    OSDMap shared = Ok(await Ais("PATCH", ais, "/item/" + item, ShareTo(aliceGroup, true)));
                    Assert.That(((OSDMap)shared["permissions"])["group_id"].AsUUID(), Is.EqualTo(aliceGroup));
                    Assert.That(StoredGroupOf(item), Is.EqualTo(aliceGroup.ToString()), "a member's change takes");
                }

                // As a non-member of another group (one a stranger made): kept as stored, on every copy.
                UUID[] others = Enumerable.Range(0, 4).Select(i => SeedItem(alice, clothing, "not shared " + i)).ToArray();
                foreach (UUID item in others)
                {
                    OSDMap refused = Ok(await Ais("PATCH", ais, "/item/" + item, ShareTo(bobGroup)));
                    Assert.That(((OSDMap)refused["permissions"])["group_id"].AsUUID(), Is.EqualTo(UUID.Zero), "the answer shows the item as stored");
                    Assert.That(StoredGroupOf(item), Is.EqualTo(UUID.Zero.ToString()), "a group the agent is not in is not set");
                }

                // Removed from the group in SQL: the next PATCH is refused, on every copy, with no wait (the bound is none).
                Scalar("DELETE FROM osgroupmembership WHERE GroupID = @g AND AgentID = @a", ("@g", aliceGroup.ToString()), ("@a", alice.Id.ToString()));
                UUID[] after = Enumerable.Range(0, 4).Select(i => SeedItem(alice, clothing, "after removal " + i)).ToArray();
                foreach (UUID item in after)
                {
                    Ok(await Ais("PATCH", ais, "/item/" + item, ShareTo(aliceGroup)));
                    Assert.That(StoredGroupOf(item), Is.EqualTo(UUID.Zero.ToString()), "a removed member's change is refused at once");
                }

                // And a clear is still allowed for an item shared earlier.
                Ok(await Ais("PATCH", ais, "/item/" + items[0], ShareTo(UUID.Zero)));
                Assert.That(StoredGroupOf(items[0]), Is.EqualTo(UUID.Zero.ToString()));
            }
        }

        [Test]
        public async Task AnotherAgentsFoldersAreNotReachableThroughOnesOwnCapability()
        {
            ViewerAccount owner = await World.CreateAccount();
            ViewerAccount other = await World.CreateAccount();
            await using (ViewerSession viewer = await ViewerSession.LogIn(World, other))
            {
                Uri ais = await viewer.Capability("InventoryAPIv3");
                UUID theirs = FolderOfType(owner, FolderType.Object);
                Assert.That((await Ais("GET", ais, "/category/" + theirs + "/children")).Status, Is.EqualTo(HttpStatusCode.NotFound));
                Assert.That((await Ais("POST", ais, "/category/" + theirs, NewFolder("intruder"))).Status, Is.EqualTo(HttpStatusCode.NotFound));
                Assert.That((await Ais("DELETE", ais, "/category/" + theirs)).Status, Is.EqualTo(HttpStatusCode.Gone));
                Assert.That(ParentOf(theirs), Is.Not.Null);
            }
        }
    }
}

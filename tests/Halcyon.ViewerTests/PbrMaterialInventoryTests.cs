using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using Halcyon.Framework;
using Halcyon.Framework.Materials;
using LibreMetaverse;
using LibreMetaverse.Assets;
using LibreMetaverse.Packets;
using LibreMetaverse.StructuredData;
using NUnit.Framework;
using static Halcyon.IntegrationTests.Viewer.NotecardTestKit;

namespace Halcyon.IntegrationTests.Viewer
{
    /// <summary>
    /// PBR material items and saving (handoff brief 17 stage c, ADR 0042 point 6, docs/pbr-materials.md "Material items and saving"): a new material item names the blank material, and
    /// <c>UpdateMaterialAgentInventory</c> and <c>UpdateMaterialTaskInventory</c> replace the asset of an item with the checked, rewritten document a viewer uploads. The inventory type of a
    /// material is 26 (<c>IT_MATERIAL</c>), its asset type 57 (<c>AT_MATERIAL</c>): llinventorytype.h, the table's "57 AT_MATERIAL" row.
    /// </summary>
    [TestFixture]
    public class PbrMaterialInventoryTests
    {
        private const sbyte MaterialInvType = 26;

        [OneTimeSetUp]
        public void StoreTheBlankMaterial()
        {
            // The test simulators leave the default asset sets out (loading them is slow): the blank material is stored from the shipped file, under the id the shipped list gives it.
            string root = HalcyonDatabase.RepositoryRoot;
            World.Assets.AddAsset(new AssetBase
            {
                FullID = GltfMaterialDocument.BlankAssetId, Name = "Blank Material", Type = (sbyte)AssetType.Material,
                Data = File.ReadAllBytes(Path.Combine(root, "bin", "assets", "MaterialsAssetSet", "blank-material.llsd")),
            }, AssetRequestInfo.InternalRequest());
        }

        /// <summary>The UDP <c>CreateInventoryItem</c> a viewer sends for a material: asset type 57, inventory type 26 (the inventory's "New Material" sends no transaction id, the editor a generated one).</summary>
        private static async Task<(UUID Item, UUID Asset)> CreateMaterialItem(ViewerSession viewer, ViewerAccount account, string name, UUID transaction, sbyte assetType = (sbyte)AssetType.Material, sbyte invType = MaterialInvType)
        {
            UUID told = UUID.Zero, toldAsset = UUID.Zero;
            viewer.Client.Network.RegisterCallback(PacketType.UpdateCreateInventoryItem, (s, e) =>
            {
                foreach (var data in ((UpdateCreateInventoryItemPacket)e.Packet).InventoryData)
                {
                    if (Utils.BytesToString(data.Name).TrimEnd('\0') == name)
                    {
                        told = data.ItemID;
                        toldAsset = data.AssetID;
                    }
                }
            });
            viewer.Client.Network.SendPacket(new CreateInventoryItemPacket
            {
                AgentData = new CreateInventoryItemPacket.AgentDataBlock { AgentID = viewer.Client.Self.AgentID, SessionID = viewer.Client.Self.SessionID },
                InventoryBlock = new CreateInventoryItemPacket.InventoryBlockBlock
                {
                    CallbackID = 11, FolderID = FolderOfType(account, FolderType.Texture), TransactionID = transaction, NextOwnerMask = Full,
                    Type = assetType, InvType = invType, WearableType = 0, Name = Utils.StringToBytes(name), Description = Utils.StringToBytes("(No Description)"),
                },
            });
            await Task.Delay(2500);
            return (told, toldAsset);
        }

        [TestCase(false, TestName = "ANewMaterialMadeWithNoTransactionNamesTheBlankMaterial")]
        [TestCase(true, TestName = "ANewMaterialMadeWithAGeneratedTransactionNamesTheBlankMaterialToo")]
        public async Task ANewMaterialItemNamesTheBlankMaterialWhateverTheTransactionSays(bool generated)
        {
            ViewerAccount alice = await World.CreateAccount();
            string name = Unique("new material");
            await using (ViewerSession viewer = await ViewerSession.LogIn(World, alice))
            {
                (UUID told, UUID toldAsset) = await CreateMaterialItem(viewer, alice, name, generated ? UUID.Random() : UUID.Zero);

                Row made = Items(alice).SingleOrDefault(i => i.Name == name);
                Assert.That(made, Is.Not.Null, "the item was made (a generated transaction id must not wait for a UDP upload that never comes)");
                Assert.That(made.Asset, Is.EqualTo(GltfMaterialDocument.BlankAssetId), "it names the blank material");
                Assert.That(told, Is.EqualTo(made.Id), "the viewer was told of the item");
                Assert.That(toldAsset, Is.EqualTo(GltfMaterialDocument.BlankAssetId), "and of its asset");
                Assert.That(Scalar("SELECT invType FROM inventoryitems WHERE inventoryID = @i", ("@i", made.Id.ToString())), Is.EqualTo((int)MaterialInvType));
                Assert.That(Scalar("SELECT assetType FROM inventoryitems WHERE inventoryID = @i", ("@i", made.Id.ToString())), Is.EqualTo((int)AssetType.Material));
            }
        }

        [TestCase((sbyte)0, TestName = "AMaterialAssetTypeWithATextureInventoryTypeIsRefused")]
        [TestCase((sbyte)-1, TestName = "AMaterialAssetTypeWithAnUnknownInventoryTypeIsRefused")]
        [TestCase((sbyte)57, TestName = "AMaterialAssetTypeWithInventoryType57IsRefused")]
        public async Task AMaterialItemOfTheWrongInventoryTypeIsRefused(sbyte invType)
        {
            ViewerAccount alice = await World.CreateAccount();
            string name = Unique("wrong inventory type");
            await using (ViewerSession viewer = await ViewerSession.LogIn(World, alice))
            {
                (UUID told, _) = await CreateMaterialItem(viewer, alice, name, UUID.Zero, invType: invType);

                Assert.That(Items(alice).Any(i => i.Name == name), Is.False, "no item");
                Assert.That(told, Is.EqualTo(UUID.Zero), "and the viewer was told of none");
            }
        }

        /// <summary>The UDP <c>LinkInventoryItem</c> a viewer sends to make a link (<c>link_inventory_array</c>): a raw packet, as LibreMetaverse has no member that sends a type other than the ones it means to.</summary>
        private static void SendLink(ViewerSession viewer, ViewerAccount account, string name, sbyte type, sbyte invType, UUID oldItem)
        {
            viewer.Client.Network.SendPacket(new LinkInventoryItemPacket
            {
                AgentData = new LinkInventoryItemPacket.AgentDataBlock { AgentID = viewer.Client.Self.AgentID, SessionID = viewer.Client.Self.SessionID },
                InventoryBlock = new LinkInventoryItemPacket.InventoryBlockBlock
                {
                    CallbackID = 12, FolderID = FolderOfType(account, FolderType.Texture), TransactionID = UUID.Zero, OldItemID = oldItem,
                    Type = type, InvType = invType, Name = Utils.StringToBytes(name), Description = Utils.StringToBytes("(No Description)"),
                },
            });
        }

        [Test]
        public async Task AUdpLinkInventoryItemMakesNoItemOfAnyTypeNowThatTheMessageIsRetired()
        {
            // Brief 17 review, finding 1: the region once made an item of any type naming any asset id from this message, with full permissions; the fix made it make links only. Brief 19 retired the message
            // (Firestorm and Cool VL Viewer send it only when the region offers no AISv3, Kokua never): the region answers none of it, so the forged ones, which are the attack, and the genuine link, which the
            // viewers now make through AISv3 (AisTests), all make nothing. This test stays as the canary that the message cannot come back to life without its rule.
            ViewerAccount alice = await World.CreateAccount();
            UUID foreign = UUID.Random();   // an asset id the sender has no right to (any id will do: the item is refused before anything looks at it)
            UUID target = SeedMaterialItem(alice, Unique("link target"));
            await using (ViewerSession viewer = await ViewerSession.LogIn(World, alice))
            {
                string forged = Unique("forged");
                SendLink(viewer, alice, forged + " 57", (sbyte)AssetType.Material, MaterialInvType, GltfMaterialDocument.BlankAssetId);
                SendLink(viewer, alice, forged + " 56", (sbyte)AssetType.Settings, 25, GltfMaterialDocument.BlankAssetId);
                SendLink(viewer, alice, forged + " 7", (sbyte)AssetType.Notecard, (sbyte)InventoryType.Notecard, foreign);
                SendLink(viewer, alice, forged + " 10", (sbyte)AssetType.LSLText, (sbyte)InventoryType.LSL, foreign);
                SendLink(viewer, alice, forged + " 0", (sbyte)AssetType.Texture, (sbyte)InventoryType.Texture, foreign);
                string link = Unique("a link");
                SendLink(viewer, alice, link, (sbyte)AssetType.Link, MaterialInvType, target);
                await Task.Delay(3000);

                Assert.That(Items(alice).Where(i => i.Name.StartsWith(forged)), Is.Empty, "no item of any type was made");
                Assert.That(Items(alice).Any(i => i.Name == link), Is.False, "the retired UDP link makes no link either: a viewer makes links through AISv3");
            }
        }

        // ---- saving: the two capabilities, driven as LibreMetaverse and the viewer drive them

        private static readonly HttpClient s_http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };

        /// <summary>A material the way the editor makes one: a metallic factor, a roughness factor and a base colour texture.</summary>
        private static AssetMaterial AMaterial(float metallic, UUID texture)
        {
            AssetMaterial material = new AssetMaterial { MetallicFactor = metallic, RoughnessFactor = 0.75f };
            material.TextureIds[0] = texture;
            return material;
        }

        /// <summary>A material item of the account's, in its Textures folder (any folder will do), naming the blank material unless told otherwise.</summary>
        private static UUID SeedMaterialItem(ViewerAccount owner, string name, uint current = Full, UUID asset = default)
        {
            return Seed(owner, FolderType.Texture, asset == UUID.Zero ? GltfMaterialDocument.BlankAssetId : asset, AssetType.Material, (InventoryType)MaterialInvType, name, Full, current, Full);
        }

        private static async Task<byte[]> FetchThroughViewerAsset(ViewerSession viewer, UUID material)
        {
            string cap = (await viewer.Capability("ViewerAsset")).ToString().TrimEnd('/');
            using (HttpResponseMessage fetched = await s_http.GetAsync(cap + "/?material_id=" + material))
            {
                Assert.That(fetched.StatusCode, Is.EqualTo(HttpStatusCode.OK), World.Logs());
                return await fetched.Content.ReadAsByteArrayAsync();
            }
        }

        private static GltfMaterialValues Read(byte[] bytes)
        {
            Assert.That(GltfMaterialDocument.TryReadAsset(bytes, out GltfMaterialValues values, out string reason), Is.True, reason);
            return values;
        }

        /// <summary>The assertion every saved material shares: Halcyon's canonical form, with the values that were sent.</summary>
        private static void AssertCanonical(byte[] stored, float metallic, UUID texture)
        {
            GltfMaterialValues values = Read(stored);
            Assert.That(stored, Is.EqualTo(GltfMaterialDocument.ToAssetBytes(values)), "Halcyon's own canonical form, not the viewer's bytes");
            Assert.That(values.Metallic, Is.EqualTo(metallic).Within(1e-6));
            Assert.That(values.Roughness, Is.EqualTo(0.75f).Within(1e-6));
            Assert.That(values.TextureIds[0], Is.EqualTo(texture.Guid));
        }

        [Test]
        public async Task LibreMetaversesCreateMaterialMakesAnItemWhoseAssetIsTheCanonicalFormWithTheValuesSent()
        {
            // CreateMaterialAsync does the viewer's own sequence (its documentation: LLMaterialEditor::saveIfNeeded): an empty material item through CreateInventoryItem, the permissions, then the
            // document through UpdateMaterialAgentInventory.
            ViewerAccount alice = await World.CreateAccount();
            UUID texture = World.AddTexture("pbr base colour").FullID;
            string name = Unique("made by the editor");
            await using (ViewerSession viewer = await ViewerSession.LogIn(World, alice))
            {
                IDictionary<string, Uri> offered = await viewer.Capabilities("UpdateMaterialAgentInventory", "UpdateMaterialTaskInventory");
                Assert.That(offered.ContainsKey("UpdateMaterialAgentInventory") && offered.ContainsKey("UpdateMaterialTaskInventory"), Is.True, "the editor needs both");
                var result = await viewer.Client.Inventory.CreateMaterialAsync(AMaterial(0.25f, texture), name, "a test material", Permissions.FullPermissions, FolderOfType(alice, FolderType.Texture));

                Assert.That(result.Success, Is.True, result.Status + " " + result.Error);
                Row made = Items(alice).Single(i => i.Name == name);
                Assert.That(made.Id, Is.EqualTo(result.ItemID));
                Assert.That(made.Asset, Is.Not.EqualTo(GltfMaterialDocument.BlankAssetId), "the upload replaced the blank material");
                Assert.That(made.Asset, Is.EqualTo(result.AssetID));
                AssetBase stored = World.Assets.GetAsset(made.Asset, AssetRequestInfo.InternalRequest());
                Assert.That(stored.Type, Is.EqualTo((sbyte)AssetType.Material));
                AssertCanonical(stored.Data, 0.25f, texture);
                Assert.That(await FetchThroughViewerAsset(viewer, made.Asset), Is.EqualTo(stored.Data), "Aperture serves type 57 through ViewerAsset (material_id)");
            }
        }

        [Test]
        public async Task AnExistingMaterialItemIsReplacedByRequestUpdateMaterialAgentInventory()
        {
            ViewerAccount alice = await World.CreateAccount();
            UUID texture = World.AddTexture("pbr replaced").FullID;
            UUID item = SeedMaterialItem(alice, Unique("existing material"));
            await using (ViewerSession viewer = await ViewerSession.LogIn(World, alice))
            {
                // The client fetches the seed after the handshake: under load the capability was not there yet ("not currently available", seen with four shards at once).
                await LoginTests.WaitFor(() => viewer.Client.Network.CurrentSim.Caps != null && viewer.Client.Network.CurrentSim.Caps.IsEventQueueRunning, "the event queue to run");
                await viewer.Client.Inventory.RequestUpdateMaterialAgentInventoryAsync(AMaterial(0.5f, texture), item);

                Row after = Items(alice).Single(i => i.Id == item);
                Assert.That(after.Asset, Is.Not.EqualTo(GltfMaterialDocument.BlankAssetId), "the item names a new asset");
                AssertCanonical(World.Assets.GetAsset(after.Asset, AssetRequestInfo.InternalRequest()).Data, 0.5f, texture);
                Assert.That(World.Assets.GetAsset(GltfMaterialDocument.BlankAssetId, AssetRequestInfo.InternalRequest()), Is.Not.Null, "the blank material itself is untouched");
            }
        }

        /// <summary>Drops the owner's material item into the object, as a viewer's drag and drop does (a UDP <c>UpdateTaskInventory</c>), and returns the item's id in the object.</summary>
        private static async Task<UUID> DropIntoBox(ViewerSession viewer, Primitive box, ViewerAccount owner, UUID item, string name)
        {
            viewer.Client.Network.SendPacket(new UpdateTaskInventoryPacket
            {
                AgentData = new UpdateTaskInventoryPacket.AgentDataBlock { AgentID = viewer.Client.Self.AgentID, SessionID = viewer.Client.Self.SessionID },
                UpdateData = new UpdateTaskInventoryPacket.UpdateDataBlock { LocalID = box.LocalID, Key = 0 },
                InventoryData = new UpdateTaskInventoryPacket.InventoryDataBlock
                {
                    ItemID = item, FolderID = FolderOfType(owner, FolderType.Texture), CreatorID = owner.Id, OwnerID = owner.Id, GroupID = UUID.Zero,
                    BaseMask = Full, OwnerMask = Full, GroupMask = 0, EveryoneMask = 0, NextOwnerMask = Full, GroupOwned = false, TransactionID = UUID.Zero,
                    Type = (sbyte)AssetType.Material, InvType = MaterialInvType, Flags = 0, SaleType = 0, SalePrice = 0, Name = Utils.StringToBytes(name), Description = new byte[0], CreationDate = 0, CRC = 0,
                },
            });
            UUID found = UUID.Zero;
            await LoginTests.WaitFor(() =>
            {
                OSDMap entry = ((OSDArray)((OSDMap)TaskContents(viewer, box.ID).GetAwaiter().GetResult().Body)["contents"]).Cast<OSDMap>().FirstOrDefault(i => i["name"].AsString() == name);
                found = entry == null ? UUID.Zero : entry["item_id"].AsUUID();
                return found != UUID.Zero;
            }, "the material to be in the object's contents", 15);
            return found;
        }

        [Test]
        public async Task AMaterialInAnObjectIsSavedByItsOwnerThroughRequestUpdateMaterialTaskInventoryAndNotByAVisitor()
        {
            ViewerAccount alice = await World.CreateAccount();
            ViewerAccount bob = await World.CreateAccount();
            UUID texture = World.AddTexture("pbr in a box").FullID;
            string name = Unique("material in a box");
            UUID agentItem = SeedMaterialItem(alice, name);
            await using (ViewerSession aliceViewer = await ViewerSession.LogIn(World, alice))
            await using (ViewerSession bobViewer = await ViewerSession.LogIn(World, bob))
            {
                Primitive box = await RezBox(aliceViewer, alice);
                UUID taskItem = await DropIntoBox(aliceViewer, box, alice, agentItem, name);
                UUID before = await TaskAsset(aliceViewer, box.ID, taskItem);

                // A visitor with no right to edit the object's contents: refused, and the item keeps its asset.
                try { await bobViewer.Client.Inventory.RequestUpdateMaterialTaskInventoryAsync(AMaterial(0.9f, texture), taskItem, box.ID); } catch (Exception) { /* a refusal may surface as an exception */ }
                await Task.Delay(1000);
                Assert.That(await TaskAsset(aliceViewer, box.ID, taskItem), Is.EqualTo(before), "Bob may not edit Alice's object: nothing changed");

                // The owner: the item names a new, canonical asset.
                await aliceViewer.Client.Inventory.RequestUpdateMaterialTaskInventoryAsync(AMaterial(0.5f, texture), taskItem, box.ID);
                UUID after = await TaskAssetAfterChange(aliceViewer, box.ID, taskItem, before);
                Assert.That(after, Is.Not.EqualTo(before));
                AssertCanonical(World.Assets.GetAsset(after, AssetRequestInfo.InternalRequest()).Data, 0.5f, texture);
            }
        }

        [Test]
        public async Task AHostileMaterialUploadedThroughTheCapabilityIsAnErrorAndNothingChanges()
        {
            ViewerAccount alice = await World.CreateAccount();
            UUID item = SeedMaterialItem(alice, Unique("hostile target"));
            await using (ViewerSession viewer = await ViewerSession.LogIn(World, alice))
            {
                LlsdResponse ticket = await viewer.PostCapability("UpdateMaterialAgentInventory", new OSDMap { ["item_id"] = OSD.FromUUID(item) });
                OSDMap offer = (OSDMap)ticket.Body;
                Assert.That(offer["state"].AsString(), Is.EqualTo("upload"), ticket.Raw);
                byte[] hostile = PbrMaterialDocumentTests.WrapperWith("{\"asset\":{\"version\":\"2.0\"},\"images\":[{\"uri\":\"data:image/png;base64,AAAA\"}],\"textures\":[{\"source\":0}],\"materials\":[{\"normalTexture\":{\"index\":0}}]}");

                using (HttpResponseMessage response = await Http.PostAsync(new Uri(offer["uploader"].AsString()), new ByteArrayContent(hostile)))
                {
                    OSDMap answer = (OSDMap)OSDParser.DeserializeLLSDXml(await response.Content.ReadAsStringAsync());
                    Assert.That(answer["state"].AsString(), Is.EqualTo("error"));
                }

                Assert.That(Items(alice).Single(i => i.Id == item).Asset, Is.EqualTo(GltfMaterialDocument.BlankAssetId), "the item is unchanged");
            }
        }

        [Test]
        public async Task AnUploaderTakesOnePostAndRefusesAnOversizedBodyWith413()
        {
            ViewerAccount alice = await World.CreateAccount();
            UUID item = SeedMaterialItem(alice, Unique("oversize target"));
            await using (ViewerSession viewer = await ViewerSession.LogIn(World, alice))
            {
                OSDMap offer = (OSDMap)(await viewer.PostCapability("UpdateMaterialAgentInventory", new OSDMap { ["item_id"] = OSD.FromUUID(item) })).Body;
                using (HttpResponseMessage big = await Http.PostAsync(new Uri(offer["uploader"].AsString()), new ByteArrayContent(new byte[GltfMaterialDocument.MaxAssetBytes + 1])))
                    Assert.That(big.StatusCode, Is.EqualTo(HttpStatusCode.RequestEntityTooLarge));

                OSDMap again = (OSDMap)(await viewer.PostCapability("UpdateMaterialAgentInventory", new OSDMap { ["item_id"] = OSD.FromUUID(item) })).Body;
                using (HttpResponseMessage good = await Http.PostAsync(new Uri(again["uploader"].AsString()), new ByteArrayContent(GltfMaterialDocument.ToAssetBytes(new GltfMaterialValues { Metallic = 0.5f }))))
                    Assert.That(good.StatusCode, Is.EqualTo(HttpStatusCode.OK));
                using (HttpResponseMessage second = await Http.PostAsync(new Uri(again["uploader"].AsString()), new ByteArrayContent(GltfMaterialDocument.ToAssetBytes(new GltfMaterialValues { Metallic = 0.6f }))))
                    Assert.That(second.StatusCode, Is.EqualTo(HttpStatusCode.NotFound), "the uploader took one post");
            }
        }

        [Test]
        public async Task AnItemThatIsNotAMaterialOrHasNoModifyGetsNoUploader()
        {
            ViewerAccount alice = await World.CreateAccount();
            UUID noModify = SeedMaterialItem(alice, Unique("no modify"), current: C | T | V);
            UUID texture = Seed(alice, FolderType.Texture, World.AddTexture("not a material").FullID, AssetType.Texture, InventoryType.Texture, Unique("a texture"), Full, Full, Full);
            await using (ViewerSession viewer = await ViewerSession.LogIn(World, alice))
            {
                foreach (UUID item in new[] { noModify, texture, UUID.Random() })
                {
                    OSDMap offer = (OSDMap)(await viewer.PostCapability("UpdateMaterialAgentInventory", new OSDMap { ["item_id"] = OSD.FromUUID(item) })).Body;
                    Assert.That(offer["state"].AsString(), Is.EqualTo("error"), item.ToString());
                }
            }
        }
    }
}

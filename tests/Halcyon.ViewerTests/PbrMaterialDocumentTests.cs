using System;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Halcyon.Framework;
using Halcyon.Framework.Materials;
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using NUnit.Framework;
using static Halcyon.IntegrationTests.Viewer.NotecardTestKit;

namespace Halcyon.IntegrationTests.Viewer
{
    /// <summary>
    /// PBR material documents through a real region (handoff brief 17 stage b, ADR 0042 points 3 and 6): a material asset a viewer uploads over UDP is stored only when it passes the checker, and
    /// <c>NewFileAgentInventory</c> takes no material (the viewer never uploads one that way: the editor uses the <c>UpdateMaterial*</c> capabilities, and today an unknown type would be stored as a texture).
    /// </summary>
    [TestFixture]
    public class PbrMaterialDocumentTests
    {
        private static byte[] WrapperWith(string json)
        {
            using (System.IO.MemoryStream s = new System.IO.MemoryStream())
            {
                s.Write(Encoding.ASCII.GetBytes("<? LLSD/Binary ?>\n{"));
                s.Write(new byte[] { 0, 0, 0, 3 });
                foreach ((string k, string v) in new[] { ("version", "1.1"), ("type", "GLTF 2.0"), ("data", json) })
                {
                    byte[] kb = Encoding.UTF8.GetBytes(k);
                    byte[] vb = Encoding.UTF8.GetBytes(v);
                    s.WriteByte((byte)'k'); s.Write(new byte[] { 0, 0, (byte)(kb.Length >> 8), (byte)kb.Length }); s.Write(kb);
                    s.WriteByte((byte)'s'); s.Write(new byte[] { 0, 0, (byte)(vb.Length >> 8), (byte)vb.Length }); s.Write(vb);
                }
                s.WriteByte((byte)'}');
                return s.ToArray();
            }
        }

        private static async Task<OSDMap> NewFile(ViewerSession viewer, ViewerAccount account, string assetType, string inventoryType, string name)
        {
            LlsdResponse ticket = await viewer.PostCapability("NewFileAgentInventory", new OSDMap
            {
                ["folder_id"] = OSD.FromUUID(FolderOfType(account, FolderType.Texture)), ["asset_type"] = OSD.FromString(assetType), ["inventory_type"] = OSD.FromString(inventoryType),
                ["name"] = OSD.FromString(name), ["description"] = OSD.FromString(""), ["next_owner_mask"] = OSD.FromInteger((int)Full), ["group_mask"] = OSD.FromInteger(0), ["everyone_mask"] = OSD.FromInteger(0),
            });
            return (OSDMap)ticket.Body;
        }

        [TestCase("material", "material")]
        [TestCase("gltf", "gltf")]
        [TestCase("glbin", "glbin")]
        [TestCase("texture", "material")]
        [TestCase("material", "texture")]
        public async Task NewFileAgentInventoryRefusesAMaterialBeforeAnUploaderIsMade(string assetType, string inventoryType)
        {
            ViewerAccount alice = await World.CreateAccount();
            string name = Unique("new file material");

            await using (ViewerSession viewer = await ViewerSession.LogIn(World, alice))
            {
                OSDMap body = await NewFile(viewer, alice, assetType, inventoryType, name);

                Assert.That(body["state"].AsString(), Is.EqualTo("error"));
                Assert.That(body["uploader"].AsString(), Is.Empty, "no uploader was made: nothing can be posted");
                Assert.That(Items(alice).Any(i => i.Name == name), Is.False, "no item either");
            }
        }

        [Test]
        public async Task NewFileAgentInventoryStillTakesATextureAndAnUnknownTypeIsStillStoredAsATexture()
        {
            // The control for the refusals above, and the report of what NewFileAgentInventory does with a type it does not know: it makes a texture upload (not changed by this stage).
            ViewerAccount alice = await World.CreateAccount();

            await using (ViewerSession viewer = await ViewerSession.LogIn(World, alice))
            {
                Assert.That((await NewFile(viewer, alice, "texture", "texture", Unique("a texture")))["state"].AsString(), Is.EqualTo("upload"));
                Assert.That((await NewFile(viewer, alice, "unheard-of", "unheard-of", Unique("an unknown")))["state"].AsString(), Is.EqualTo("upload"), "characterisation: an unknown type is a texture upload");
            }
        }

        [Test]
        public async Task ANewMaterialMadeOverUdpWithNoTransactionNeverStoresAnAssetThatFailsTheCheck()
        {
            // The inventory's "New Material" is a UDP CreateInventoryItem of type 57 with a null transaction id. The region used to store a one-byte asset for it; the store now refuses that, and the
            // request must be a refusal, not a failure of the session (stage 17c makes the item name the blank material). What holds in both: no item of the request names an asset that fails the check, and the
            // session still works.
            ViewerAccount alice = await World.CreateAccount();
            string name = Unique("new material");
            await using (ViewerSession viewer = await ViewerSession.LogIn(World, alice))
            {
                viewer.Client.Network.SendPacket(new LibreMetaverse.Packets.CreateInventoryItemPacket
                {
                    AgentData = new LibreMetaverse.Packets.CreateInventoryItemPacket.AgentDataBlock { AgentID = viewer.Client.Self.AgentID, SessionID = viewer.Client.Self.SessionID },
                    InventoryBlock = new LibreMetaverse.Packets.CreateInventoryItemPacket.InventoryBlockBlock
                    {
                        CallbackID = 11, FolderID = FolderOfType(alice, FolderType.Texture), TransactionID = UUID.Zero, NextOwnerMask = Full,
                        Type = (sbyte)AssetType.Material, InvType = (sbyte)InventoryType.Unknown, WearableType = 0,
                        Name = Utils.StringToBytes(name), Description = Utils.StringToBytes(""),
                    },
                });
                await Task.Delay(2000);

                foreach (Row made in Items(alice).Where(i => i.Name == name))
                {
                    AssetBase asset = World.Assets.GetAsset(made.Asset, AssetRequestInfo.InternalRequest());
                    Assert.That(asset, Is.Not.Null, "an item that exists names an asset that exists");
                    Assert.That(GltfMaterialDocument.TryReadAsset(asset.Data, out _, out string reason), Is.True, reason);
                }

                Assert.That((await NewFile(viewer, alice, "texture", "texture", Unique("after"))) ["state"].AsString(), Is.EqualTo("upload"), "the session still works");
            }
        }

        [Test]
        public async Task AHostileMaterialUploadedOverUdpStoresNothing()
        {
            ViewerAccount alice = await World.CreateAccount();
            await using (ViewerSession viewer = await ViewerSession.LogIn(World, alice))
            {
                byte[] hostile = WrapperWith("{\"asset\":{\"version\":\"2.0\"},\"images\":[{\"uri\":\"data:image/png;base64,AAAA\"}],\"textures\":[{\"source\":0}],\"materials\":[{\"normalTexture\":{\"index\":0}}]}");
                Assert.That(GltfMaterialDocument.TryReadAsset(hostile, out _, out _), Is.False, "the premise");
                UUID transaction = UUID.Random();
                UUID expected = UUID.Combine(transaction, viewer.Client.Self.SecureSessionID);

                Task<UUID> upload = viewer.Client.Assets.RequestUploadAsync(AssetType.Material, hostile, false, transaction);
                await Task.WhenAny(upload, Task.Delay(15000));
                await Task.Delay(1000);

                Assert.That(World.Assets.GetAsset(expected, AssetRequestInfo.InternalRequest()), Is.Null, "the upload was refused and nothing was stored");
            }
        }

        [Test]
        public async Task AMaterialThatPassesTheCheckUploadedOverUdpIsStoredAsSent()
        {
            ViewerAccount alice = await World.CreateAccount();
            await using (ViewerSession viewer = await ViewerSession.LogIn(World, alice))
            {
                GltfMaterialValues values = new GltfMaterialValues { Metallic = 0.5f };
                values.TextureIds[0] = Guid.NewGuid();
                byte[] good = GltfMaterialDocument.ToAssetBytes(values);
                UUID transaction = UUID.Random();
                UUID expected = UUID.Combine(transaction, viewer.Client.Self.SecureSessionID);

                await viewer.Client.Assets.RequestUploadAsync(AssetType.Material, good, false, transaction);

                AssetBase stored = World.Assets.GetAsset(expected, AssetRequestInfo.InternalRequest());
                Assert.That(stored, Is.Not.Null);
                Assert.That(stored.Type, Is.EqualTo((sbyte)AssetType.Material));
                Assert.That(stored.Data, Is.EqualTo(good), "stored as it was sent: the capabilities of the next stage store the rewrite");
            }
        }
    }
}

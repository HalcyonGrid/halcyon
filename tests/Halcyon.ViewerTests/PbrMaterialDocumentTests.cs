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
        internal static byte[] WrapperWith(string json)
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

        // Changed on purpose (brief 17 review, finding 4): this was "...IsStoredAsSent". A passing material is stored as Halcyon's rewrite of the checked values, never the bytes the viewer sent.
        [Test]
        public async Task AMaterialThatPassesTheCheckUploadedOverUdpIsStoredAsHalcyonsRewrite()
        {
            ViewerAccount alice = await World.CreateAccount();
            await using (ViewerSession viewer = await ViewerSession.LogIn(World, alice))
            {
                byte[] sent = WrapperWith("{\"asset\":{\"version\":\"2.0\",\"generator\":\"a viewer\"},\"extras\":{\"k\":\"v\"},\"materials\":[{\"name\":\"mine\",\"pbrMetallicRoughness\":{\"metallicFactor\":0.5}}]}");
                Assert.That(GltfMaterialDocument.TryReadAsset(sent, out GltfMaterialValues values, out string reason), Is.True, reason);
                UUID transaction = UUID.Random();
                UUID expected = UUID.Combine(transaction, viewer.Client.Self.SecureSessionID);

                await viewer.Client.Assets.RequestUploadAsync(AssetType.Material, sent, false, transaction);

                AssetBase stored = World.Assets.GetAsset(expected, AssetRequestInfo.InternalRequest());
                Assert.That(stored, Is.Not.Null);
                Assert.That(stored.Type, Is.EqualTo((sbyte)AssetType.Material));
                Assert.That(stored.Data, Is.EqualTo(GltfMaterialDocument.ToAssetBytes(values)), "Halcyon's rewrite, not the bytes that were sent");
                Assert.That(stored.Data, Is.Not.EqualTo(sent));
            }
        }
    }
}

using System;
using System.IO;
using System.Linq;
using System.Text;
using Chattel;
using Halcyon.Framework.Materials;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// The one choke point of the material asset rule (handoff brief 17 stage b, ADR 0042 point 3): <c>AssetStore.AddAsset</c> stores an asset of type 57 only when it passes <see cref="GltfMaterialDocument"/>, from
    /// whatever origin, stores it as it was given (the rewrite is the capabilities' job), and takes no asset of type 58 or 59 (the glTF scene and binary: no Halcyon path stores them). Nothing refused is stored.
    /// </summary>
    [TestFixture]
    public class AssetStoreMaterialTests
    {
        private string m_directory;

        [SetUp]
        public void SetUp()
        {
            m_directory = Path.Combine(Path.GetTempPath(), "halcyon-assetstore-material-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(m_directory);
        }

        [TearDown]
        public void TearDown()
        {
            try { Directory.Delete(m_directory, true); } catch (IOException) { }
        }

        private AssetStore NewStore()
        {
            return new AssetStore(new ChattelConfiguration(m_directory));
        }

        private static AssetBase Asset(sbyte type, byte[] data)
        {
            AssetBase asset = new AssetBase(UUID.Random(), "a material");
            asset.Type = type;
            asset.Data = data;
            return asset;
        }

        private static byte[] HostileBytes()
        {
            // a viewer-shaped wrapper whose image is an embedded data URI: what a viewer's image loader would decode on every observer's machine
            string json = "{\"asset\":{\"version\":\"2.0\"},\"images\":[{\"uri\":\"data:image/png;base64,AAAA\"}],\"textures\":[{\"source\":0}],\"materials\":[{\"normalTexture\":{\"index\":0}}]}";
            // the wrapper is binary with a length in front of each string: written by hand here, as a viewer would
            using (MemoryStream s = new MemoryStream())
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

        [Test]
        public void AMaterialThatPassesTheCheckIsStoredAsGivenNotRewritten()
        {
            AssetStore store = NewStore();
            GltfMaterialValues values = new GltfMaterialValues { Metallic = 0.5f };
            values.TextureIds[0] = Guid.NewGuid();
            // a passing asset that is not Halcyon's own bytes (the wrapper in notation): the store keeps what it was given
            byte[] given = Encoding.UTF8.GetBytes("<? llsd/notation ?>\n{'version':'1.0','type':'GLTF 2.0','data':'" + GltfMaterialDocument.ToJson(values).Replace("\\", "\\\\").Replace("'", "\\'") + "'}");
            Assert.That(GltfMaterialDocument.TryReadAsset(given, out _, out _), Is.True, "the premise");
            AssetBase asset = Asset((sbyte)AssetType.Material, given);

            store.AddAsset(asset, AssetRequestInfo.GenericNetRequest());

            AssetBase read = store.GetAsset(asset.FullID, AssetRequestInfo.InternalRequest());
            Assert.That(read, Is.Not.Null);
            Assert.That(read.Data, Is.EqualTo(given));
        }

        [Test]
        public void AHostileMaterialIsRefusedAndNothingIsStored([Values] bool fromTheNetwork)
        {
            AssetStore store = NewStore();
            AssetBase asset = Asset((sbyte)AssetType.Material, HostileBytes());
            Assert.That(GltfMaterialDocument.TryReadAsset(asset.Data, out _, out _), Is.False, "the premise: the checker refuses it");

            AssetRequestInfo origin = fromTheNetwork ? AssetRequestInfo.GenericNetRequest() : AssetRequestInfo.InternalRequest();
            NotSupportedException e = Assert.Throws<NotSupportedException>(() => store.AddAsset(asset, origin));

            Assert.That(e.Message, Does.Not.Contain("data:image"), "the refusal never carries the document");
            Assert.That(store.GetAsset(asset.FullID, AssetRequestInfo.InternalRequest()), Is.Null);
        }

        [TestCase(new byte[] { 1, 2, 3 })]
        [TestCase(new byte[0])]
        public void NotAMaterialAtAllIsRefused(byte[] data)
        {
            AssetStore store = NewStore();
            AssetBase asset = Asset((sbyte)AssetType.Material, data);
            Assert.Throws<NotSupportedException>(() => store.AddAsset(asset, AssetRequestInfo.InternalRequest()));
            Assert.That(store.GetAsset(asset.FullID, AssetRequestInfo.InternalRequest()), Is.Null);
        }

        [Test]
        public void ANullDataMaterialIsRefusedNotACrash()
        {
            AssetStore store = NewStore();
            Assert.Throws<NotSupportedException>(() => store.AddAsset(Asset((sbyte)AssetType.Material, null), AssetRequestInfo.InternalRequest()));
        }

        [Test]
        public void TheBlankMaterialPassesTheCheckAndIsStored()
        {
            AssetStore store = NewStore();
            AssetBase asset = Asset((sbyte)AssetType.Material, GltfMaterialDocument.ToAssetBytes(new GltfMaterialValues()));
            store.AddAsset(asset, AssetRequestInfo.GenericNetRequest());
            Assert.That(store.GetAsset(asset.FullID, AssetRequestInfo.InternalRequest()), Is.Not.Null);
        }

        [TestCase((sbyte)58, "glTF scene")]
        [TestCase((sbyte)59, "glTF binary")]
        public void TheGltfSceneAndBinaryTypesAreRefusedFromEveryOrigin(sbyte type, string what)
        {
            AssetStore store = NewStore();
            foreach (AssetRequestInfo origin in new[] { AssetRequestInfo.GenericNetRequest(), AssetRequestInfo.InternalRequest() })
            {
                AssetBase asset = Asset(type, new byte[] { 1, 2, 3 });
                Assert.Throws<NotSupportedException>(() => store.AddAsset(asset, origin), what);
                Assert.That(store.GetAsset(asset.FullID, AssetRequestInfo.InternalRequest()), Is.Null, what);
            }
        }

        [Test]
        public void OtherTypesAreUnaffected()
        {
            AssetStore store = NewStore();
            foreach (AssetType type in new[] { AssetType.Texture, AssetType.Settings, AssetType.Notecard, AssetType.Mesh })
            {
                AssetBase asset = Asset((sbyte)type, new byte[] { 1, 2, 3, 4 });
                Assert.DoesNotThrow(() => store.AddAsset(asset, AssetRequestInfo.InternalRequest()), type.ToString());
            }
        }
    }
}

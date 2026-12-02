using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using Halcyon.Framework.Materials;
using LibreMetaverse;
using LibreMetaverse.Assets;
using LibreMetaverse.StructuredData;
using NUnit.Framework;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// The material document checker (handoff brief 17 stage b, ADR 0042 point 3): what a material asset or a <c>gltf_json</c> override may hold, what is kept, clamped and dropped, the override rule, and the
    /// canonical form Halcyon writes. The viewer-shaped assets below are written by hand from the viewer's own functions (<c>LLGLTFMaterial::setFromModel</c>, <c>writeToModel</c>,
    /// <c>setFromTexture</c>, <c>writeToTexture</c>, <c>getOverrideLLSD</c>), not made by the code under test. Every reason is a fixed phrase: a test holds that none carries the input.
    /// </summary>
    [TestFixture]
    public class GltfMaterialDocumentTests
    {
        private const string One = "11111111-1111-1111-1111-111111111111";
        private const string Two = "22222222-2222-2222-2222-222222222222";
        private const string Three = "33333333-3333-3333-3333-333333333333";
        private const string Four = "44444444-4444-4444-4444-444444444444";

        /// <summary>What a viewer writes for a material with every field set (tinygltf: doubles widened from single precision, five image and texture entries, the occlusion texture a copy of the metallic-roughness one).</summary>
        private const string ViewerJson =
            "{\"asset\":{\"version\":\"2.0\"},\"images\":[{\"uri\":\"" + One + "\"},{\"uri\":\"" + Two + "\"},{\"uri\":\"" + Three + "\"},{\"uri\":\"" + Four + "\"},{\"uri\":\"" + Three + "\"}],"
            + "\"textures\":[{\"source\":0},{\"source\":1},{\"source\":2},{\"source\":3},{\"source\":4}],"
            + "\"materials\":[{\"alphaCutoff\":0.30000001192092896,\"alphaMode\":\"MASK\",\"doubleSided\":true,\"emissiveFactor\":[0.5,0.6000000238418579,0.699999988079071],"
            + "\"emissiveTexture\":{\"index\":3,\"extensions\":{\"KHR_texture_transform\":{\"offset\":[0.0,0.0],\"rotation\":0.0,\"scale\":[1.0,1.0]}}},"
            + "\"normalTexture\":{\"index\":1},\"occlusionTexture\":{\"index\":4},"
            + "\"pbrMetallicRoughness\":{\"baseColorFactor\":[0.10000000149011612,0.20000000298023224,0.30000001192092896,0.4000000059604645],"
            + "\"baseColorTexture\":{\"index\":0,\"extensions\":{\"KHR_texture_transform\":{\"offset\":[0.25,-2.0],\"rotation\":1.5707963705062866,\"scale\":[2.0,0.5]}}},"
            + "\"metallicFactor\":0.25,\"metallicRoughnessTexture\":{\"index\":2},\"roughnessFactor\":0.75}}]}";

        private static GltfMaterialValues ViewerValues()
        {
            GltfMaterialValues v = new GltfMaterialValues();
            v.TextureIds[0] = Guid.Parse(One);
            v.TextureIds[1] = Guid.Parse(Two);
            v.TextureIds[2] = Guid.Parse(Three);
            v.TextureIds[3] = Guid.Parse(Four);
            v.Transforms[0] = new GltfTransformValues { OffsetX = 0.25f, OffsetY = -2f, ScaleX = 2f, ScaleY = 0.5f, Rotation = 1.5707964f };
            Array.Copy(new[] { 0.1f, 0.2f, 0.3f, 0.4f }, v.BaseColor, 4);
            Array.Copy(new[] { 0.5f, 0.6f, 0.7f }, v.Emissive, 3);
            v.Metallic = 0.25f;
            v.Roughness = 0.75f;
            v.AlphaMode = 2;
            v.AlphaCutoff = 0.3f;
            v.DoubleSided = true;
            return v;
        }

        // ---- LLSD wrappers, written here by hand (big-endian lengths) so that the production writer is not the oracle of the production reader ----

        private static void Int32Be(MemoryStream s, int value)
        {
            s.WriteByte((byte)(value >> 24));
            s.WriteByte((byte)(value >> 16));
            s.WriteByte((byte)(value >> 8));
            s.WriteByte((byte)value);
        }

        private static void Text(MemoryStream s, char tag, string text)
        {
            byte[] b = Encoding.UTF8.GetBytes(text);
            s.WriteByte((byte)tag);
            Int32Be(s, b.Length);
            s.Write(b, 0, b.Length);
        }

        private static byte[] BinaryMap(bool header, params (string Key, string Value)[] entries)
        {
            MemoryStream s = new MemoryStream();
            if (header)
                s.Write(Encoding.ASCII.GetBytes("<? LLSD/Binary ?>\n"));
            s.WriteByte((byte)'{');
            Int32Be(s, entries.Length);
            foreach (var e in entries)
            {
                Text(s, 'k', e.Key);
                Text(s, 's', e.Value);
            }
            s.WriteByte((byte)'}');
            return s.ToArray();
        }

        private static byte[] Wrap(string json, string version = "1.1", string type = "GLTF 2.0", bool header = true)
        {
            return BinaryMap(header, ("version", version), ("type", type), ("data", json));
        }

        private static string NotationEscape(string s)
        {
            return s.Replace("\\", "\\\\").Replace("'", "\\'");
        }

        private static byte[] NotationWrap(string json)
        {
            return Encoding.UTF8.GetBytes("<? llsd/notation ?>\n{'version':'1.1','type':'GLTF 2.0','data':'" + NotationEscape(json) + "'}");
        }

        private static byte[] XmlWrap(string json)
        {
            string escaped = json.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");
            return Encoding.UTF8.GetBytes("<?xml version=\"1.0\" encoding=\"UTF-8\"?><llsd><map><key>version</key><string>1.1</string><key>type</key><string>GLTF 2.0</string><key>data</key><string>" + escaped + "</string></map></llsd>");
        }

        private static void AssertRead(byte[] asset, GltfMaterialValues expected)
        {
            Assert.That(GltfMaterialDocument.TryReadAsset(asset, out GltfMaterialValues values, out string reason), Is.True, reason);
            Assert.That(values, Is.EqualTo(expected));
        }

        private static void AssertRefusedJson(string json, string why = null)
        {
            Assert.That(GltfMaterialDocument.TryReadJson(json, out GltfMaterialValues values, out string reason), Is.False, why ?? "should be refused");
            Assert.That(values, Is.Null);
            Assert.That(reason, Is.Not.Empty);
            Assert.That(reason, Does.Not.Contain(One).And.Not.Contain("data:").And.Not.Contain("http"), "a reason is a fixed phrase, never the text");
        }

        private static string Minimal(string material = "{}", string images = null, string textures = null, string extra = null)
        {
            StringBuilder sb = new StringBuilder("{\"asset\":{\"version\":\"2.0\"}");
            if (images != null)
                sb.Append(",\"images\":").Append(images);
            if (textures != null)
                sb.Append(",\"textures\":").Append(textures);
            sb.Append(",\"materials\":[").Append(material).Append(']');
            if (extra != null)
                sb.Append(',').Append(extra);
            return sb.Append('}').ToString();
        }

        private static string OneImage(string uri)
        {
            return "[{\"uri\":\"" + uri + "\"}]";
        }

        private static string WithBaseTexture(string uri)
        {
            return Minimal("{\"pbrMetallicRoughness\":{\"baseColorTexture\":{\"index\":0}}}", OneImage(uri), "[{\"source\":0}]");
        }

        // ---- a viewer's document reads ----

        [Test]
        public void AViewerShapedAssetReadsWithEveryValue()
        {
            AssertRead(Wrap(ViewerJson), ViewerValues());
        }

        [Test]
        public void ABinaryWrapperWithoutItsHeaderLineAndWithOtherHeaderSpellingsReads()
        {
            AssertRead(Wrap(ViewerJson, header: false), ViewerValues());

            MemoryStream s = new MemoryStream();
            s.Write(Encoding.ASCII.GetBytes("<?llsd/binary?>\n"));
            s.Write(Wrap(ViewerJson, header: false));
            AssertRead(s.ToArray(), ViewerValues());
        }

        [Test]
        public void VersionOneZeroAndOneOneAreAccepted()
        {
            AssertRead(Wrap(ViewerJson, version: "1.0"), ViewerValues());
            AssertRead(Wrap(ViewerJson, version: "1.1"), ViewerValues());
        }

        [Test]
        public void NotationAndXmlWrappersRead()
        {
            AssertRead(NotationWrap(ViewerJson), ViewerValues());
            AssertRead(XmlWrap(ViewerJson), ViewerValues());
        }

        [Test]
        public void AnUppercaseTextureIdReadsAndIsStoredInLowerCase()
        {
            string json = WithBaseTexture("ABCDEF01-2345-6789-ABCD-EF0123456789");
            Assert.That(GltfMaterialDocument.TryReadJson(json, out GltfMaterialValues v, out string reason), Is.True, reason);
            Assert.That(v.TextureIds[0], Is.EqualTo(Guid.Parse("abcdef01-2345-6789-abcd-ef0123456789")));
            Assert.That(GltfMaterialDocument.ToJson(v), Does.Contain("abcdef01-2345-6789-abcd-ef0123456789"));
        }

        [Test]
        public void ADocumentWithNoMaterialIsTheBlankMaterial()
        {
            Assert.That(GltfMaterialDocument.TryReadJson("{\"asset\":{\"version\":\"2.0\"}}", out GltfMaterialValues v, out string reason), Is.True, reason);
            Assert.That(v, Is.EqualTo(new GltfMaterialValues()));
        }

        [Test]
        public void ATransformWithWholeNumbersReadsEvenThoughTheViewerReadsOnlyRealNumbers()
        {
            // The viewer's vec2FromJson wants a real (a JSON number with a fraction): "[2,1]" is read by it as "no transform". LibreMetaverse writes whole numbers that way (see the
            // LibreMetaverse test below), and a document must not be refused for it; Halcyon rewrites it with a fraction, so what an observer reads is what was meant.
            string json = Minimal("{\"pbrMetallicRoughness\":{\"baseColorTexture\":{\"index\":0,\"extensions\":{\"KHR_texture_transform\":{\"offset\":[1,-2],\"scale\":[2,3],\"rotation\":1}}}}}", OneImage(One), "[{\"source\":0}]");
            Assert.That(GltfMaterialDocument.TryReadJson(json, out GltfMaterialValues v, out string reason), Is.True, reason);
            Assert.That(v.Transforms[0], Is.EqualTo(new GltfTransformValues { OffsetX = 1, OffsetY = -2, ScaleX = 2, ScaleY = 3, Rotation = 1 }));
        }

        [Test]
        public void ATransformThatIsNotTwoNumbersIsTheViewersDefault()
        {
            // llgltfmaterial_templates.h / vec2FromJson: a wrong shape is the default, not an error.
            string json = Minimal("{\"pbrMetallicRoughness\":{\"baseColorTexture\":{\"index\":0,\"extensions\":{\"KHR_texture_transform\":{\"offset\":[1],\"scale\":\"big\",\"rotation\":\"x\"}}}}}", OneImage(One), "[{\"source\":0}]");
            Assert.That(GltfMaterialDocument.TryReadJson(json, out GltfMaterialValues v, out string reason), Is.True, reason);
            Assert.That(v.Transforms[0].IsDefault, Is.True);
        }

        [Test]
        public void ExtrasFlagsAreRead()
        {
            string json = Minimal("{\"extras\":{\"override_alpha_mode\":true,\"override_double_sided\":true,\"other\":1}}");
            Assert.That(GltfMaterialDocument.TryReadJson(json, out GltfMaterialValues v, out string reason), Is.True, reason);
            Assert.That(v.OverrideAlphaMode, Is.True);
            Assert.That(v.OverrideDoubleSided, Is.True);
        }

        [Test]
        public void AnExtensionRequiredThatIsTheTransformIsAccepted()
        {
            Assert.That(GltfMaterialDocument.TryReadJson(Minimal(extra: "\"extensionsRequired\":[\"KHR_texture_transform\"],\"extensionsUsed\":[\"KHR_texture_transform\"]"), out _, out string reason), Is.True, reason);
        }

        // ---- LibreMetaverse ----

        private static AssetMaterial LibreMetaverseMaterial()
        {
            AssetMaterial m = new AssetMaterial();
            GltfMaterialValues v = ViewerValues();
            for (int i = 0; i < 4; i++)
            {
                m.TextureIds[i] = new UUID(v.TextureIds[i]);
                m.SetTextureOffset(i, new Vector2(v.Transforms[i].OffsetX, v.Transforms[i].OffsetY));
                m.SetTextureScale(i, new Vector2(v.Transforms[i].ScaleX, v.Transforms[i].ScaleY));
                m.SetTextureRotation(i, v.Transforms[i].Rotation);
            }
            m.BaseColorFactor = new Color4(0.1f, 0.2f, 0.3f, 0.4f);
            m.EmissiveFactor = new Vector3(0.5f, 0.6f, 0.7f);
            m.MetallicFactor = 0.25f;
            m.RoughnessFactor = 0.75f;
            m.AlphaMode = GltfAlphaMode.Mask;
            m.AlphaCutoff = 0.3f;
            m.DoubleSided = true;
            return m;
        }

        [Test]
        public void ADocumentLibreMetaverseWritesReads()
        {
            // Measured: LibreMetaverse 3.3.0 writes whole numbers of a transform without a fraction ("scale":[2,0.5]) and a single-precision value widened to a double.
            string json = LibreMetaverseMaterial().ToJson();
            Assert.That(json, Does.Contain("\"scale\":[2,0.5]"));
            Assert.That(GltfMaterialDocument.TryReadJson(json, out GltfMaterialValues v, out string reason), Is.True, reason);
            Assert.That(v, Is.EqualTo(ViewerValues()));
            AssertRead(Wrap(json), ViewerValues());
        }

        [Test]
        public void TheBytesLibreMetaversesAssetMaterialEncodesAreNotAViewersAsset()
        {
            // Characterisation (Measured, LibreMetaverse 3.3.0): AssetMaterial.Encode() makes the bare JSON, with no LLSD wrapper, and its Decode() reads only that. A viewer's material asset is
            // the wrapper, so the bare form is not stored as an asset (a viewer could not read it); the JSON inside it reads as a document (TryReadJson), for a caller that rewrites.
            AssetMaterial m = LibreMetaverseMaterial();
            m.Encode();
            Assert.That(GltfMaterialDocument.TryReadAsset(m.AssetData, out GltfMaterialValues v, out string reason), Is.False);
            Assert.That(v, Is.Null);
            Assert.That(reason, Is.Not.Empty);
            Assert.That(GltfMaterialDocument.TryReadJson(Encoding.UTF8.GetString(m.AssetData), out v, out reason), Is.True, reason);
            Assert.That(v, Is.EqualTo(ViewerValues()));
        }

        [Test]
        public void WhatHalcyonWritesReadsBackAndLibreMetaverseReadsItsJson()
        {
            byte[] bytes = GltfMaterialDocument.ToAssetBytes(ViewerValues());
            AssertRead(bytes, ViewerValues());

            // The wrapper is LLSD binary that LibreMetaverse's own parser reads, with the viewer's three keys.
            OSDMap map = (OSDMap)OSDParser.DeserializeLLSDBinary(bytes);
            Assert.That(map.Keys.OrderBy(k => k), Is.EqualTo(new[] { "data", "type", "version" }));
            Assert.That(map["version"].AsString(), Is.EqualTo("1.1"));
            Assert.That(map["type"].AsString(), Is.EqualTo("GLTF 2.0"));

            // And the glTF inside it is read by LibreMetaverse's AssetMaterial with the same values (its Decode reads the bare JSON only, see above).
            AssetMaterial lm = new AssetMaterial(UUID.Random(), Encoding.UTF8.GetBytes(map["data"].AsString()));
            Assert.That(lm.Decode(), Is.True);
            GltfMaterialValues expected = ViewerValues();
            for (int i = 0; i < 4; i++)
            {
                Assert.That(lm.TextureIds[i].Guid, Is.EqualTo(expected.TextureIds[i]));
                Assert.That(lm.TextureTransforms[i].Offset.X, Is.EqualTo(expected.Transforms[i].OffsetX));
                Assert.That(lm.TextureTransforms[i].Offset.Y, Is.EqualTo(expected.Transforms[i].OffsetY));
                Assert.That(lm.TextureTransforms[i].Scale.X, Is.EqualTo(expected.Transforms[i].ScaleX));
                Assert.That(lm.TextureTransforms[i].Scale.Y, Is.EqualTo(expected.Transforms[i].ScaleY));
                Assert.That(lm.TextureTransforms[i].Rotation, Is.EqualTo(expected.Transforms[i].Rotation));
            }
            Assert.That(lm.BaseColorFactor, Is.EqualTo(new Color4(0.1f, 0.2f, 0.3f, 0.4f)));
            Assert.That(lm.EmissiveFactor, Is.EqualTo(new Vector3(0.5f, 0.6f, 0.7f)));
            Assert.That(lm.MetallicFactor, Is.EqualTo(0.25f));
            Assert.That(lm.RoughnessFactor, Is.EqualTo(0.75f));
            Assert.That(lm.AlphaMode, Is.EqualTo(GltfAlphaMode.Mask));
            Assert.That(lm.AlphaCutoff, Is.EqualTo(0.3f));
            Assert.That(lm.DoubleSided, Is.True);
        }

        // ---- refused ----

        [TestCase("data:image/png;base64,iVBORw0KGgo=")]
        [TestCase("http://example.com/a.png")]
        [TestCase("https://example.com/a.png")]
        [TestCase("file:///etc/passwd")]
        [TestCase("../../etc/passwd")]
        [TestCase("textures/a.png")]
        [TestCase("a.png")]
        [TestCase("")]
        [TestCase("11111111-1111-1111-1111-111111111111.png")]
        [TestCase("{11111111-1111-1111-1111-111111111111}")]
        [TestCase("11111111111111111111111111111111")]
        [TestCase(" 11111111-1111-1111-1111-111111111111")]
        public void AnImageThatIsNotATextureIdIsRefused(string uri)
        {
            AssertRefusedJson(WithBaseTexture(uri));
        }

        [TestCase("{\"bufferView\":0}")]
        [TestCase("{\"uri\":\"" + One + "\",\"mimeType\":\"image/png\"}")]
        [TestCase("{\"uri\":\"" + One + "\",\"bufferView\":0}")]
        [TestCase("{\"uri\":\"" + One + "\",\"name\":\"x\"}")]
        [TestCase("{\"mimeType\":\"image/png\"}")]
        [TestCase("{}")]
        [TestCase("{\"uri\":5}")]
        [TestCase("{\"uri\":null}")]
        [TestCase("\"" + One + "\"")]
        [TestCase("[]")]
        public void AnImageIsExactlyOneUri(string image)
        {
            AssertRefusedJson(Minimal("{}", "[" + image + "]", "[{\"source\":0}]"));
        }

        [TestCase("buffers")]
        [TestCase("bufferViews")]
        [TestCase("accessors")]
        [TestCase("meshes")]
        [TestCase("nodes")]
        [TestCase("scenes")]
        [TestCase("skins")]
        [TestCase("animations")]
        [TestCase("cameras")]
        public void SceneDataIsRefusedWhateverItHolds(string key)
        {
            AssertRefusedJson(Minimal(extra: "\"" + key + "\":[]"));
            AssertRefusedJson(Minimal(extra: "\"" + key + "\":[{\"a\":1}]"));
        }

        [Test]
        public void ASceneIndexIsRefused()
        {
            AssertRefusedJson(Minimal(extra: "\"scene\":0"));
        }

        [Test]
        public void TwoMaterialsAreRefused()
        {
            AssertRefusedJson("{\"asset\":{\"version\":\"2.0\"},\"materials\":[{},{}]}");
        }

        [Test]
        public void NineImagesAreRefusedAndEightAreNot()
        {
            string Images(int n) { return "[" + string.Join(",", Enumerable.Repeat("{\"uri\":\"" + One + "\"}", n)) + "]"; }
            string Textures(int n) { return "[" + string.Join(",", Enumerable.Range(0, n).Select(i => "{\"source\":" + i + "}")) + "]"; }

            Assert.That(GltfMaterialDocument.TryReadJson(Minimal(images: Images(8), textures: Textures(8)), out _, out string reason), Is.True, reason);
            AssertRefusedJson(Minimal(images: Images(9), textures: Textures(8)), "nine images");
            AssertRefusedJson(Minimal(images: Images(8), textures: Textures(9)), "nine textures");
        }

        [TestCase("[{\"source\":1}]")]
        [TestCase("[{\"source\":-1}]")]
        [TestCase("[{}]")]
        [TestCase("[{\"source\":\"0\"}]")]
        [TestCase("[{\"source\":0.0}]")]
        public void ATextureSourceOutOfRangeIsRefused(string textures)
        {
            AssertRefusedJson(Minimal("{}", OneImage(One), textures));
        }

        [TestCase("{\"normalTexture\":{\"index\":1}}")]
        [TestCase("{\"normalTexture\":{\"index\":-1}}")]
        [TestCase("{\"normalTexture\":{}}")]
        [TestCase("{\"pbrMetallicRoughness\":{\"baseColorTexture\":{\"index\":7}}}")]
        [TestCase("{\"emissiveTexture\":{\"index\":\"0\"}}")]
        public void ATextureIndexOutOfRangeIsRefused(string material)
        {
            AssertRefusedJson(Minimal(material, OneImage(One), "[{\"source\":0}]"));
        }

        [TestCase("{\"pbrMetallicRoughness\":{\"metallicFactor\":1e999}}")]
        [TestCase("{\"pbrMetallicRoughness\":{\"metallicFactor\":1e39}}")]
        [TestCase("{\"pbrMetallicRoughness\":{\"metallicFactor\":-1e39}}")]
        [TestCase("{\"pbrMetallicRoughness\":{\"roughnessFactor\":3.5e38}}")]
        [TestCase("{\"alphaCutoff\":1e39}")]
        [TestCase("{\"emissiveFactor\":[0,0,1e39]}")]
        [TestCase("{\"pbrMetallicRoughness\":{\"baseColorFactor\":[1,1,1,1e999]}}")]
        public void ANumberThatIsNotAFiniteSinglePrecisionFloatIsRefused(string material)
        {
            AssertRefusedJson(Minimal(material));
        }

        [TestCase("\"offset\":[1e39,0]")]
        [TestCase("\"scale\":[1,-1e999]")]
        [TestCase("\"rotation\":1e39")]
        public void ATransformNumberThatIsNotFiniteIsRefused(string transform)
        {
            AssertRefusedJson(Minimal("{\"pbrMetallicRoughness\":{\"baseColorTexture\":{\"index\":0,\"extensions\":{\"KHR_texture_transform\":{" + transform + "}}}}}", OneImage(One), "[{\"source\":0}]"));
        }

        [TestCase("{\"pbrMetallicRoughness\":{\"metallicFactor\":\"1\"}}")]
        [TestCase("{\"pbrMetallicRoughness\":{\"baseColorFactor\":[1,1,1]}}")]
        [TestCase("{\"pbrMetallicRoughness\":{\"baseColorFactor\":\"red\"}}")]
        [TestCase("{\"emissiveFactor\":[1,1]}")]
        [TestCase("{\"alphaMode\":1}")]
        [TestCase("{\"doubleSided\":\"yes\"}")]
        [TestCase("{\"alphaCutoff\":null}")]
        [TestCase("{\"pbrMetallicRoughness\":[]}")]
        public void AValueOfTheWrongTypeIsRefused(string material)
        {
            AssertRefusedJson(Minimal(material));
        }

        [TestCase("[\"KHR_materials_clearcoat\"]")]
        [TestCase("[\"KHR_texture_transform\",\"KHR_draco_mesh_compression\"]")]
        [TestCase("[1]")]
        [TestCase("\"KHR_texture_transform\"")]
        public void AnExtensionRequiredThatIsNotTheTransformIsRefused(string required)
        {
            AssertRefusedJson(Minimal(extra: "\"extensionsRequired\":" + required));
        }

        [Test]
        public void ADuplicateKeyIsRefused()
        {
            AssertRefusedJson("{\"asset\":{\"version\":\"2.0\"},\"materials\":[{\"alphaCutoff\":0.1,\"alphaCutoff\":0.9}]}");
            AssertRefusedJson("{\"asset\":{\"version\":\"2.0\"},\"materials\":[{}],\"materials\":[{}]}");
        }

        [TestCase("")]
        [TestCase("   ")]
        [TestCase("not json")]
        [TestCase("[]")]
        [TestCase("\"text\"")]
        [TestCase("{\"asset\":")]
        [TestCase("{\"asset\":{}} trailing")]
        [TestCase("{\"asset\":{},}")]
        [TestCase("{/*c*/\"asset\":{}}")]
        public void TextThatIsNotAJsonObjectIsRefused(string json)
        {
            AssertRefusedJson(json);
        }

        [Test]
        public void NestingDeeperThanSixteenIsRefusedAndSixteenIsNot()
        {
            // The object is level 1, so an array of 15 levels under an unknown key is 16 in all.
            string Nested(int arrays) { return "{\"x\":" + new string('[', arrays) + "1" + new string(']', arrays) + ",\"asset\":{\"version\":\"2.0\"}}"; }

            Assert.That(GltfMaterialDocument.TryReadJson(Nested(15), out _, out string reason), Is.True, reason);
            AssertRefusedJson(Nested(16), "depth 17");
            AssertRefusedJson(Nested(5000), "depth 5000");
        }

        [Test]
        public void TheJsonLimitIsEightKiBOfBytes()
        {
            string Padded(int length)
            {
                string head = "{\"asset\":{\"version\":\"2.0\",\"generator\":\"";
                string tail = "\"}}";
                return head + new string('g', length - head.Length - tail.Length) + tail;
            }

            Assert.That(Encoding.UTF8.GetByteCount(Padded(8192)), Is.EqualTo(8192));
            Assert.That(GltfMaterialDocument.TryReadJson(Padded(8192), out _, out string reason), Is.True, reason);
            Assert.That(GltfMaterialDocument.TryReadJson(Padded(8193), out _, out reason), Is.False);
            Assert.That(reason, Does.Contain("8 KiB"));

            // Bytes, not characters: 4093 two-byte characters are 8186 bytes of text plus the fixed 20 are over.
            string head2 = "{\"asset\":{\"version\":\"2.0\",\"generator\":\"";
            string multi = head2 + new string('é', (8192 - head2.Length - 3) / 2 + 1) + "\"}}";
            Assert.That(multi.Length, Is.LessThanOrEqualTo(8192));
            Assert.That(Encoding.UTF8.GetByteCount(multi), Is.GreaterThan(8192));
            Assert.That(GltfMaterialDocument.TryReadJson(multi, out _, out reason), Is.False, "it is the bytes that are counted");
        }

        // ---- the wrapper ----

        [Test]
        public void AnAssetOverSixteenKiBIsRefusedBeforeAnythingReadsIt()
        {
            byte[] big = new byte[16 * 1024 + 1];
            Array.Fill(big, (byte)'{');   // would be a deep notation map if anything parsed it
            Assert.That(GltfMaterialDocument.TryReadAsset(big, out GltfMaterialValues v, out string reason), Is.False);
            Assert.That(v, Is.Null);
            Assert.That(reason, Does.Contain("16 KiB"));

            byte[] justOver = BinaryMap(true, ("version", "1.1"), ("type", "GLTF 2.0"), ("data", ViewerJson), ("pad", new string(' ', 16 * 1024)));
            Assert.That(justOver.Length, Is.GreaterThan(16 * 1024));
            Assert.That(GltfMaterialDocument.TryReadAsset(justOver, out _, out reason), Is.False);
        }

        [Test]
        public void AnEmptyOrMissingAssetIsRefused()
        {
            Assert.That(GltfMaterialDocument.TryReadAsset(null, out _, out string reason), Is.False);
            Assert.That(reason, Is.Not.Empty);
            Assert.That(GltfMaterialDocument.TryReadAsset(new byte[0], out _, out reason), Is.False);
        }

        [Test]
        public void TheDataStringOfAnAssetIsHeldToEightKiBInEveryFormat()
        {
            string Padded(int length)
            {
                string head = "{\"asset\":{\"version\":\"2.0\",\"generator\":\"";
                string tail = "\"}}";
                return head + new string('g', length - head.Length - tail.Length) + tail;
            }

            foreach (Func<string, byte[]> wrap in new Func<string, byte[]>[] { j => Wrap(j), j => NotationWrap(j), j => XmlWrap(j) })
            {
                Assert.That(GltfMaterialDocument.TryReadAsset(wrap(Padded(8192)), out _, out string reason), Is.True, reason);
                Assert.That(GltfMaterialDocument.TryReadAsset(wrap(Padded(8193)), out _, out reason), Is.False);
                Assert.That(reason, Is.Not.Empty);
            }
        }

        [TestCase("2.0")]
        [TestCase("1.2")]
        [TestCase("")]
        [TestCase("1")]
        public void AVersionThatIsNotAcceptedIsRefused(string version)
        {
            Assert.That(GltfMaterialDocument.TryReadAsset(Wrap(ViewerJson, version: version), out _, out string reason), Is.False);
            Assert.That(reason, Does.Contain("version"));
        }

        [TestCase("GLTF 1.0")]
        [TestCase("gltf 2.0")]
        [TestCase("")]
        [TestCase("GLTF 2.0 ")]
        public void AWrongTypeIsRefused(string type)
        {
            Assert.That(GltfMaterialDocument.TryReadAsset(Wrap(ViewerJson, type: type), out _, out string reason), Is.False);
            Assert.That(reason, Does.Contain("type"));
        }

        [Test]
        public void ABinaryMapWithANestedValueOrAnotherTypeIsRefused()
        {
            // data is a nested map: 'a'/'{' ... ; data is an integer; version is a real.
            MemoryStream nested = new MemoryStream();
            nested.Write(Encoding.ASCII.GetBytes("<? LLSD/Binary ?>\n"));
            nested.WriteByte((byte)'{'); Int32Be(nested, 3);
            Text(nested, 'k', "version"); Text(nested, 's', "1.1");
            Text(nested, 'k', "type"); Text(nested, 's', "GLTF 2.0");
            Text(nested, 'k', "data");
            nested.WriteByte((byte)'{'); Int32Be(nested, 1); Text(nested, 'k', "x"); Text(nested, 's', "y"); nested.WriteByte((byte)'}');
            nested.WriteByte((byte)'}');
            Assert.That(GltfMaterialDocument.TryReadAsset(nested.ToArray(), out _, out string reason), Is.False, "a nested map");

            MemoryStream integer = new MemoryStream();
            integer.Write(Encoding.ASCII.GetBytes("<? LLSD/Binary ?>\n"));
            integer.WriteByte((byte)'{'); Int32Be(integer, 3);
            Text(integer, 'k', "version"); Text(integer, 's', "1.1");
            Text(integer, 'k', "type"); Text(integer, 's', "GLTF 2.0");
            Text(integer, 'k', "data"); integer.WriteByte((byte)'i'); Int32Be(integer, 7);
            integer.WriteByte((byte)'}');
            Assert.That(GltfMaterialDocument.TryReadAsset(integer.ToArray(), out _, out reason), Is.False, "data an integer");
        }

        [Test]
        public void ABinaryMapOfNineKeysIsRefusedAndEightAreNot()
        {
            (string, string)[] Entries(int n) => new[] { ("version", "1.1"), ("type", "GLTF 2.0"), ("data", ViewerJson) }
                .Concat(Enumerable.Range(0, n - 3).Select(i => ("k" + i, "v"))).ToArray();

            Assert.That(GltfMaterialDocument.TryReadAsset(BinaryMap(true, Entries(8)), out _, out string reason), Is.True, reason);
            Assert.That(GltfMaterialDocument.TryReadAsset(BinaryMap(true, Entries(9)), out _, out reason), Is.False);
            Assert.That(reason, Is.Not.Empty);
        }

        [Test]
        public void AMalformedBinaryMapIsRefusedWhateverIsWrongWithIt()
        {
            byte[] good = Wrap(ViewerJson);

            // truncated at every place within the structure, not only at the end
            for (int cut = 18; cut < 90; cut += 3)
                Assert.That(GltfMaterialDocument.TryReadAsset(good.Take(cut).ToArray(), out _, out _), Is.False, "cut at " + cut);

            // bytes after the closing brace
            Assert.That(GltfMaterialDocument.TryReadAsset(good.Concat(new byte[] { 0x7b }).ToArray(), out _, out _), Is.False, "trailing byte");

            // a key whose declared length runs past the end, and a negative length
            MemoryStream longKey = new MemoryStream();
            longKey.Write(Encoding.ASCII.GetBytes("<? LLSD/Binary ?>\n"));
            longKey.WriteByte((byte)'{'); Int32Be(longKey, 1); longKey.WriteByte((byte)'k'); Int32Be(longKey, int.MaxValue); longKey.Write(Encoding.ASCII.GetBytes("version"));
            Assert.That(GltfMaterialDocument.TryReadAsset(longKey.ToArray(), out _, out _), Is.False, "length past the end");

            MemoryStream negative = new MemoryStream();
            negative.Write(Encoding.ASCII.GetBytes("<? LLSD/Binary ?>\n"));
            negative.WriteByte((byte)'{'); Int32Be(negative, 1); negative.WriteByte((byte)'k'); Int32Be(negative, -1);
            Assert.That(GltfMaterialDocument.TryReadAsset(negative.ToArray(), out _, out _), Is.False, "negative length");

            // a count that is not the number of entries
            byte[] wrongCount = (byte[])good.Clone();
            wrongCount[18 + 4] = 2;
            Assert.That(GltfMaterialDocument.TryReadAsset(wrongCount, out _, out _), Is.False, "count 2 with three entries");

            // invalid UTF-8 in a string
            byte[] bad = BinaryMap(true, ("version", "1.1"), ("type", "GLTF 2.0"), ("data", "xyz"));
            int at = Array.LastIndexOf(bad, (byte)'z');
            bad[at] = 0xff;
            Assert.That(GltfMaterialDocument.TryReadAsset(bad, out _, out _), Is.False, "invalid UTF-8");
        }

        // ---- the bytes a stock 7.2.5 viewer sends (brief 91) ----
        // LLBufferedAssetUploadInfo::prepareUpload in Firestorm_Release_7.2.5.81788 writes `mContents.length() + 1` bytes, the std::string's terminating NUL included, so a buffered upload (a material's
        // asset among them) ends in one 0x00 after the map's closing brace; 7.3.0 (Linden's "Stop appending NUL bytes to buffered asset uploads", 2026-11-02) writes `length()`. Second Life accepts both, so
        // Halcyon must. The map is a std::map, so the keys come sorted: data, type, version. Both bodies below are the whole file the viewer posts, written out byte for byte from
        // LLSDBinaryFormatter (the header line, '{', a big-endian count, 'k' and 's' with big-endian lengths, '}') and tinygltf 2.x's writer (defaults left out: a new empty material is
        // {"asset":{"version":"2.0"},"materials":[{}]}), not made by the code under test.

        private const string Viewer725NewEmptyMaterialHex =
            "3c3f204c4c53442f42696e617279203f3e0a7b000000036b0000000464617461730000002c7b226173736574223a7b2276657273696f6e223a22322e30227d2c226d6174657269616c73223a5b7b7d5d7d"
            + "6b00000004747970657300000008474c544620322e306b0000000776657273696f6e7300000003312e317d00";

        private const string Viewer725BaseColourMaterialHex =
            "3c3f204c4c53442f42696e617279203f3e0a7b000000036b0000000464617461730000006a7b226173736574223a7b2276657273696f6e223a22322e30227d2c226d6174657269616c73223a5b7b227062724d6574616c6c6963526f7567686e657373223a7b2262617365436f6c6f72466163746f72223a5b302e352c302e32352c302e37352c312e305d7d7d5d7d"
            + "6b00000004747970657300000008474c544620322e306b0000000776657273696f6e7300000003312e317d00";

        [Test]
        public void ANewEmptyMaterialAsA725ViewerSendsItReadsAsTheBlankMaterial()
        {
            byte[] sent = Convert.FromHexString(Viewer725NewEmptyMaterialHex);
            Assert.That(sent[^1], Is.EqualTo((byte)0), "the viewer's own trailing NUL");
            Assert.That(sent[^2], Is.EqualTo((byte)'}'));

            AssertRead(sent, new GltfMaterialValues());
        }

        [Test]
        public void AMaterialWithABaseColourAsA725ViewerSendsItReads()
        {
            byte[] sent = Convert.FromHexString(Viewer725BaseColourMaterialHex);
            Assert.That(sent[^1], Is.EqualTo((byte)0));

            GltfMaterialValues expected = new GltfMaterialValues();
            Array.Copy(new[] { 0.5f, 0.25f, 0.75f, 1f }, expected.BaseColor, 4);
            AssertRead(sent, expected);
        }

        [Test]
        public void The730BodyWithNoTrailingNulStillReadsAndBothFormsStoreTheSameBytes()
        {
            byte[] with = Convert.FromHexString(Viewer725BaseColourMaterialHex);
            byte[] without = with.Take(with.Length - 1).ToArray();

            Assert.That(GltfMaterialDocument.TryReadAsset(with, out GltfMaterialValues a, out string reason), Is.True, reason);
            Assert.That(GltfMaterialDocument.TryReadAsset(without, out GltfMaterialValues b, out reason), Is.True, reason);
            Assert.That(a, Is.EqualTo(b));
            Assert.That(GltfMaterialDocument.ToAssetBytes(a), Is.EqualTo(GltfMaterialDocument.ToAssetBytes(b)), "what is stored is Halcyon's rewrite, never the bytes that came, so the NUL is not kept");
            Assert.That(GltfMaterialDocument.ToAssetBytes(a)[^1], Is.EqualTo((byte)'}'));
        }

        [Test]
        public void OnlyOneTrailingNulIsTheViewersAndAnythingMoreIsStillRefused()
        {
            byte[] good = Wrap(ViewerJson);

            Assert.That(GltfMaterialDocument.TryReadAsset(good.Concat(new byte[] { 0 }).ToArray(), out _, out _), Is.True, "one NUL");
            Assert.That(GltfMaterialDocument.TryReadAsset(good.Concat(new byte[] { 0, 0 }).ToArray(), out _, out string reason), Is.False, "two NULs");
            Assert.That(reason, Is.Not.Empty);
            Assert.That(GltfMaterialDocument.TryReadAsset(good.Concat(new byte[] { 0, 0x7b }).ToArray(), out _, out _), Is.False, "a NUL and another byte");
            Assert.That(GltfMaterialDocument.TryReadAsset(good.Concat(new byte[] { 0x0a }).ToArray(), out _, out _), Is.False, "a newline is not the viewer's byte");
            Assert.That(GltfMaterialDocument.TryReadAsset(good.Concat(new byte[] { 0x7b, 0 }).ToArray(), out _, out _), Is.False, "a byte and then a NUL");

            // a NUL inside the structure is no help either: the closing brace must be there for the one NUL to follow
            byte[] noBrace = good.Take(good.Length - 1).Concat(new byte[] { 0 }).ToArray();
            Assert.That(GltfMaterialDocument.TryReadAsset(noBrace, out _, out _), Is.False, "a NUL in place of the brace");

            // a bare NUL after a truncated map
            Assert.That(GltfMaterialDocument.TryReadAsset(good.Take(40).Concat(new byte[] { 0 }).ToArray(), out _, out _), Is.False, "truncated, then a NUL");
        }

        [Test]
        public void ADuplicateKeyInABinaryMapIsRefused()
        {
            byte[] dup = BinaryMap(true, ("version", "1.1"), ("version", "1.0"), ("type", "GLTF 2.0"), ("data", ViewerJson));
            Assert.That(GltfMaterialDocument.TryReadAsset(dup, out _, out _), Is.False);
        }

        [Test]
        public void AMissingKeyIsRefused()
        {
            Assert.That(GltfMaterialDocument.TryReadAsset(BinaryMap(true, ("version", "1.1"), ("data", ViewerJson)), out _, out _), Is.False);
            Assert.That(GltfMaterialDocument.TryReadAsset(BinaryMap(true, ("type", "GLTF 2.0"), ("data", ViewerJson)), out _, out _), Is.False);
            Assert.That(GltfMaterialDocument.TryReadAsset(BinaryMap(true, ("version", "1.1"), ("type", "GLTF 2.0")), out _, out _), Is.False);
        }

        [TestCase("<? llsd/notation ?>\n{'version':'1.1','type':'GLTF 2.0','data':5}")]
        [TestCase("<? llsd/notation ?>\n{'version':'1.1','type':'GLTF 2.0','data':[]}")]
        [TestCase("<? llsd/notation ?>\n{'version':1.1,'type':'GLTF 2.0','data':'{}'}")]
        [TestCase("<? llsd/notation ?>\n['version','type']")]
        [TestCase("<? llsd/notation ?>\n{'version':'1.1','type':'GLTF 2.0','data':'{}','x':{'y':'z'}}")]
        [TestCase("<? llsd/notation ?>\n{'version':'1.1','type':'GLTF 2.0','data':b(3)\"abc\"}")]
        [TestCase("{}")]
        [TestCase("<? llsd/xml ?><llsd><map><key>version</key><string>1.1</string><key>type</key><string>GLTF 2.0</string><key>data</key><integer>1</integer></map></llsd>")]
        [TestCase("<?xml version=\"1.0\"?><!DOCTYPE llsd [<!ENTITY x \"y\">]><llsd><map><key>data</key><string>&x;</string></map></llsd>")]
        [TestCase("garbage that is no format at all")]
        public void NotationAndXmlOfTheWrongShapeAreRefused(string text)
        {
            Assert.That(GltfMaterialDocument.TryReadAsset(Encoding.UTF8.GetBytes(text), out GltfMaterialValues v, out string reason), Is.False);
            Assert.That(v, Is.Null);
            Assert.That(reason, Is.Not.Empty);
        }

        [Test]
        public void NotationThatNestsTooDeeplyIsRefusedByTheGuard()
        {
            string deep = "<? llsd/notation ?>\n{'version':'1.1','type':'GLTF 2.0','data':'{}','x':" + new string('[', 40) + new string(']', 40) + "}";
            Assert.That(GltfMaterialDocument.TryReadAsset(Encoding.UTF8.GetBytes(deep), out _, out _), Is.False);
        }

        [Test]
        public void ABinaryMapOtherThanTheMaterialShapeIsRefusedNotBlindlyRead()
        {
            // A header-less map whose count is huge is not mistaken for binary: it falls to the notation reader, which refuses it.
            byte[] notBinary = Encoding.UTF8.GetBytes("{\u0001\u0002\u0003\u0004");
            Assert.That(GltfMaterialDocument.TryReadAsset(notBinary, out _, out _), Is.False);
        }

        // ---- clamped, kept, dropped ----

        private GltfMaterialValues ReadMaterial(string material, string images = null, string textures = null)
        {
            Assert.That(GltfMaterialDocument.TryReadJson(Minimal(material, images, textures), out GltfMaterialValues v, out string reason), Is.True, reason);
            return v;
        }

        [Test]
        public void MetallicRoughnessAndAlphaCutoffAreClampedToZeroToOne()
        {
            GltfMaterialValues high = ReadMaterial("{\"pbrMetallicRoughness\":{\"metallicFactor\":7,\"roughnessFactor\":2.5},\"alphaCutoff\":5}");
            Assert.That(new[] { high.Metallic, high.Roughness, high.AlphaCutoff }, Is.EqualTo(new[] { 1f, 1f, 1f }));
            GltfMaterialValues low = ReadMaterial("{\"pbrMetallicRoughness\":{\"metallicFactor\":-7,\"roughnessFactor\":-0.5},\"alphaCutoff\":-5}");
            Assert.That(new[] { low.Metallic, low.Roughness, low.AlphaCutoff }, Is.EqualTo(new[] { 0f, 0f, 0f }));
        }

        [Test]
        public void ColourFactorsAreClampedToZeroToOne()
        {
            GltfMaterialValues v = ReadMaterial("{\"pbrMetallicRoughness\":{\"baseColorFactor\":[2,-1,0.5,9]},\"emissiveFactor\":[3,-3,0.25]}");
            Assert.That(v.BaseColor, Is.EqualTo(new[] { 1f, 0f, 0.5f, 1f }));
            Assert.That(v.Emissive, Is.EqualTo(new[] { 1f, 0f, 0.25f }));
        }

        [Test]
        public void TransformComponentsAreClampedToAMagnitudeOfAMillion()
        {
            GltfMaterialValues v = ReadMaterial("{\"pbrMetallicRoughness\":{\"baseColorTexture\":{\"index\":0,\"extensions\":{\"KHR_texture_transform\":{\"offset\":[1e30,-1e30],\"scale\":[2e6,-2e6],\"rotation\":5e8}}}}}",
                OneImage(One), "[{\"source\":0}]");
            Assert.That(v.Transforms[0], Is.EqualTo(new GltfTransformValues { OffsetX = 1e6f, OffsetY = -1e6f, ScaleX = 1e6f, ScaleY = -1e6f, Rotation = 1e6f }));
        }

        [TestCase("MASK", 2)]
        [TestCase("BLEND", 1)]
        [TestCase("OPAQUE", 0)]
        [TestCase("mask", 0)]
        [TestCase("banana", 0)]
        [TestCase("", 0)]
        public void TheAlphaModeIsTheViewersThreeValues(string mode, int expected)
        {
            Assert.That(ReadMaterial("{\"alphaMode\":\"" + mode + "\"}").AlphaMode, Is.EqualTo(expected));
        }

        [Test]
        public void AnAbsentFieldIsTheGltfDefault()
        {
            GltfMaterialValues v = ReadMaterial("{}");
            Assert.That(v.BaseColor, Is.EqualTo(new[] { 1f, 1f, 1f, 1f }));
            Assert.That(v.Emissive, Is.EqualTo(new[] { 0f, 0f, 0f }));
            Assert.That(v.Metallic, Is.EqualTo(1f));
            Assert.That(v.Roughness, Is.EqualTo(1f));
            Assert.That(v.AlphaMode, Is.EqualTo(0));
            Assert.That(v.AlphaCutoff, Is.EqualTo(0.5f));
            Assert.That(v.DoubleSided, Is.False);
        }

        [Test]
        public void DroppedFieldsAreNotKeptAndDoNotComeBack()
        {
            string json = "{\"asset\":{\"version\":\"2.0\",\"generator\":\"SecretGenerator\"},\"foo\":{\"bar\":1},"
                + "\"images\":[{\"uri\":\"" + One + "\"},{\"uri\":\"" + Two + "\"},{\"uri\":\"" + Three + "\"}],"
                + "\"samplers\":[{\"magFilter\":9729}],"
                + "\"textures\":[{\"source\":0,\"sampler\":0,\"name\":\"SecretTextureName\"},{\"source\":1},{\"source\":2}],"
                + "\"materials\":[{\"name\":\"SecretMaterialName\",\"occlusionTexture\":{\"index\":2,\"strength\":0.5},\"extensions\":{\"KHR_materials_emissive_strength\":{\"emissiveStrength\":9}},"
                + "\"pbrMetallicRoughness\":{\"baseColorTexture\":{\"index\":0,\"texCoord\":1},\"metallicRoughnessTexture\":{\"index\":1}},\"extras\":{\"note\":\"SecretNote\"}}]}";
            Assert.That(GltfMaterialDocument.TryReadJson(json, out GltfMaterialValues v, out string reason), Is.True, reason);
            Assert.That(v.TextureIds[2], Is.EqualTo(Guid.Parse(Two)), "the metallic-roughness texture is the second image");

            string back = GltfMaterialDocument.ToJson(v);
            foreach (string dropped in new[] { "SecretGenerator", "SecretTextureName", "SecretMaterialName", "SecretNote", "generator", "foo", "samplers", "sampler", "texCoord", "strength", "KHR_materials", "emissiveStrength", "name" })
                Assert.That(back, Does.Not.Contain(dropped), dropped);
            Assert.That(back, Does.Not.Contain(Three), "the occlusion texture of the document is ignored: it is rewritten as the metallic-roughness one");
        }

        // ---- the override rule ----

        private static GltfOverride ReadOverride(string material, string images = null, string textures = null)
        {
            Assert.That(GltfMaterialDocument.TryReadOverride(Minimal(material, images, textures), out GltfOverride value, out string reason), Is.True, reason);
            Assert.That(value, Is.Not.Null);
            return value;
        }

        [Test]
        public void AMaterialAtItsDefaultsIsNoOverride()
        {
            Assert.That(ReadOverride("{}").IsEmpty, Is.True);
            Assert.That(ReadOverride("{\"pbrMetallicRoughness\":{\"baseColorFactor\":[1,1,1,1],\"metallicFactor\":1,\"roughnessFactor\":1},\"emissiveFactor\":[0,0,0],\"alphaMode\":\"OPAQUE\",\"alphaCutoff\":0.5,\"doubleSided\":false}").IsEmpty, Is.True);
            Assert.That(GltfMaterialDocument.TryReadOverride(Minimal(), out GltfOverride value, out _), Is.True);
            Assert.That(value.Face, Is.EqualTo(0u), "the caller names the face");
        }

        [Test]
        public void OnlyAFieldThatDiffersFromItsDefaultIsAnOverride()
        {
            GltfOverride o = ReadOverride("{\"pbrMetallicRoughness\":{\"metallicFactor\":0.5,\"roughnessFactor\":1,\"baseColorFactor\":[1,1,1,0.5]},\"alphaCutoff\":0.5,\"emissiveFactor\":[0,0.25,0]}");
            Assert.That(o.Metallic, Is.EqualTo(0.5f));
            Assert.That(o.Roughness, Is.Null, "roughness 1 is the default");
            Assert.That(o.BaseColor, Is.EqualTo(new[] { 1f, 1f, 1f, 0.5f }), "the whole colour when any component differs");
            Assert.That(o.AlphaCutoff, Is.Null);
            Assert.That(o.Emissive, Is.EqualTo(new[] { 0f, 0.25f, 0f }));
            Assert.That(o.AlphaMode, Is.Null);
            Assert.That(o.DoubleSided, Is.Null);
        }

        [Test]
        public void TheTwoExtrasFlagsMakeAnOverrideOfADefault()
        {
            GltfOverride plain = ReadOverride("{\"alphaMode\":\"OPAQUE\",\"doubleSided\":false}");
            Assert.That(plain.AlphaMode, Is.Null);
            Assert.That(plain.DoubleSided, Is.Null);

            GltfOverride flagged = ReadOverride("{\"alphaMode\":\"OPAQUE\",\"doubleSided\":false,\"extras\":{\"override_alpha_mode\":true,\"override_double_sided\":true}}");
            Assert.That(flagged.AlphaMode, Is.EqualTo(0));
            Assert.That(flagged.DoubleSided, Is.False);

            GltfOverride notDefault = ReadOverride("{\"alphaMode\":\"BLEND\",\"doubleSided\":true}");
            Assert.That(notDefault.AlphaMode, Is.EqualTo(1));
            Assert.That(notDefault.DoubleSided, Is.True);
        }

        [Test]
        public void ATextureIdIsAnOverrideWhenItIsNotNullAndTheNoTextureIdIsKept()
        {
            string images = "[{\"uri\":\"" + One + "\"},{\"uri\":\"ffffffff-ffff-ffff-ffff-ffffffffffff\"},{\"uri\":\"00000000-0000-0000-0000-000000000000\"}]";
            string textures = "[{\"source\":0},{\"source\":1},{\"source\":2}]";
            GltfOverride o = ReadOverride("{\"normalTexture\":{\"index\":0},\"emissiveTexture\":{\"index\":1},\"pbrMetallicRoughness\":{\"baseColorTexture\":{\"index\":2}}}", images, textures);
            Assert.That(o.NormalTexture, Is.EqualTo(Guid.Parse(One)));
            Assert.That(o.EmissiveTexture, Is.EqualTo(GltfOverride.OverrideToNoTexture), "ffffffff-... is kept as itself");
            Assert.That(o.BaseColorTexture, Is.Null, "a null id is not an override");
            Assert.That(o.MetallicRoughnessTexture, Is.Null);
        }

        [Test]
        public void ATransformIsAnOverrideFieldByField()
        {
            string tex = "\"baseColorTexture\":{\"index\":0,\"extensions\":{\"KHR_texture_transform\":{\"offset\":[0.0,0.0],\"scale\":[2.0,1.0],\"rotation\":0.0}}}";
            GltfOverride o = ReadOverride("{\"pbrMetallicRoughness\":{" + tex + "}}", OneImage("00000000-0000-0000-0000-000000000000"), "[{\"source\":0}]");
            Assert.That(o.BaseColorTransform, Is.Not.Null);
            Assert.That(o.BaseColorTransform.Offset, Is.Null);
            Assert.That(o.BaseColorTransform.Scale, Is.EqualTo(new[] { 2f, 1f }));
            Assert.That(o.BaseColorTransform.Rotation, Is.Null);
            Assert.That(o.NormalTransform, Is.Null);
            Assert.That(o.BaseColorTexture, Is.Null);
        }

        [Test]
        public void AnOverrideIsNormalisedAndMatchesWhatTheMaterialSaysByTheViewersRule()
        {
            // The same document read as a material and as an override agree field by field.
            string material = "{\"pbrMetallicRoughness\":{\"metallicFactor\":0.25,\"baseColorFactor\":[0.5,0.5,0.5,1]},\"alphaMode\":\"MASK\",\"alphaCutoff\":0.3,\"doubleSided\":true}";
            GltfMaterialValues v = ReadMaterial(material);
            GltfOverride o = ReadOverride(material);
            Assert.That(o.Metallic, Is.EqualTo(v.Metallic));
            Assert.That(o.AlphaMode, Is.EqualTo(v.AlphaMode));
            Assert.That(o.AlphaCutoff, Is.EqualTo(v.AlphaCutoff));
            Assert.That(o.DoubleSided, Is.EqualTo(v.DoubleSided));
            Assert.That(o.Copy().Normalise(), Is.True);
        }

        [Test]
        public void AnOverrideIsRefusedByTheSameChecks()
        {
            Assert.That(GltfMaterialDocument.TryReadOverride(WithBaseTexture("data:image/png;base64,AAAA"), out GltfOverride value, out string reason), Is.False);
            Assert.That(value, Is.Null);
            Assert.That(reason, Does.Not.Contain("data:"));
            Assert.That(GltfMaterialDocument.TryReadOverride("", out value, out _), Is.False, "an empty string clears the override: the caller handles that before it asks");
            Assert.That(GltfMaterialDocument.TryReadOverride(null, out value, out _), Is.False);
            Assert.That(GltfMaterialDocument.TryReadOverride(Minimal("{\"alphaCutoff\":1e39}"), out value, out _), Is.False);
        }

        // ---- what Halcyon writes ----

        [Test]
        public void TheBlankMaterialIsWrittenInTheViewersShape()
        {
            // LLGLTFMaterial::writeToModel: no texture is written without an id or a transform, the emissive factor only when it is not the default, the extras only when a flag is set and
            // its field is the default. This text is read from that function, not made by running the code.
            Assert.That(GltfMaterialDocument.ToJson(new GltfMaterialValues()),
                Is.EqualTo("{\"asset\":{\"version\":\"2.0\"},\"materials\":[{\"pbrMetallicRoughness\":{\"baseColorFactor\":[1,1,1,1],\"metallicFactor\":1,\"roughnessFactor\":1},\"alphaMode\":\"OPAQUE\",\"alphaCutoff\":0.5,\"doubleSided\":false}]}"));
        }

        [Test]
        public void ATextureIsWrittenOnlyWithAnIdOrATransformAndTheOcclusionTextureIsTheMetallicRoughnessOne()
        {
            GltfMaterialValues v = new GltfMaterialValues();
            v.TextureIds[GltfMaterialValues.NormalSlot] = Guid.Parse(One);
            v.Transforms[GltfMaterialValues.EmissiveSlot] = new GltfTransformValues { ScaleX = 2f };   // a transform and no id: written with the null id
            string json = GltfMaterialDocument.ToJson(v);

            using JsonDocument doc = JsonDocument.Parse(json);
            JsonElement root = doc.RootElement;
            JsonElement material = root.GetProperty("materials")[0];
            Assert.That(root.GetProperty("images").GetArrayLength(), Is.EqualTo(2));
            Assert.That(root.GetProperty("textures").GetArrayLength(), Is.EqualTo(2));
            Assert.That(material.TryGetProperty("normalTexture", out _), Is.True);
            Assert.That(material.TryGetProperty("emissiveTexture", out _), Is.True);
            Assert.That(material.TryGetProperty("occlusionTexture", out _), Is.False, "no metallic-roughness texture, so no occlusion texture");
            Assert.That(material.GetProperty("pbrMetallicRoughness").TryGetProperty("baseColorTexture", out _), Is.False);
            Assert.That(material.GetProperty("pbrMetallicRoughness").TryGetProperty("metallicRoughnessTexture", out _), Is.False);
            Assert.That(root.GetProperty("images")[1].GetProperty("uri").GetString(), Is.EqualTo("00000000-0000-0000-0000-000000000000"));

            v.TextureIds[GltfMaterialValues.MetallicRoughnessSlot] = Guid.Parse(Two);
            string withMr = GltfMaterialDocument.ToJson(v);
            using JsonDocument doc2 = JsonDocument.Parse(withMr);
            JsonElement root2 = doc2.RootElement;
            JsonElement m2 = root2.GetProperty("materials")[0];
            int mr = m2.GetProperty("pbrMetallicRoughness").GetProperty("metallicRoughnessTexture").GetProperty("index").GetInt32();
            int occ = m2.GetProperty("occlusionTexture").GetProperty("index").GetInt32();
            Assert.That(mr, Is.Not.EqualTo(occ), "its own entry, as the viewer allocates one for each");
            Assert.That(root2.GetProperty("images")[root2.GetProperty("textures")[occ].GetProperty("source").GetInt32()].GetProperty("uri").GetString(), Is.EqualTo(Two));
        }

        [Test]
        public void TheExtrasAndTheEmissiveFactorAreWrittenByTheViewersRules()
        {
            GltfMaterialValues v = new GltfMaterialValues { OverrideAlphaMode = true, OverrideDoubleSided = true };
            string json = GltfMaterialDocument.ToJson(v);
            Assert.That(json, Does.Contain("\"extras\":{\"override_alpha_mode\":true,\"override_double_sided\":true}"));
            Assert.That(json, Does.Not.Contain("emissiveFactor"));

            v.AlphaMode = 1;
            v.DoubleSided = true;
            v.Emissive[0] = 0.5f;
            json = GltfMaterialDocument.ToJson(v);
            Assert.That(json, Does.Not.Contain("extras"), "a flag matters only while the field is its default");
            Assert.That(json, Does.Contain("\"emissiveFactor\":[0.5,0,0]"));
            Assert.That(json, Does.Contain("\"alphaMode\":\"BLEND\""));
        }

        [Test]
        public void ATransformIsWrittenWithRealNumbersBecauseTheViewerReadsNoOther()
        {
            // llgltfmaterial.cpp vec2FromJson and floatFromJson take a transform number only when it is a real, and tinygltf reads "2" as an integer (tiny_gltf.h, ParseJsonAsValue): "scale":[2,1] is
            // read by the viewer as the default scale. So every whole number of a transform is written with a fraction.
            GltfMaterialValues v = new GltfMaterialValues();
            v.TextureIds[0] = Guid.Parse(One);
            v.Transforms[0] = new GltfTransformValues { OffsetX = 3f, OffsetY = -4f, ScaleX = 2f, ScaleY = 1e6f, Rotation = 0f };
            string json = GltfMaterialDocument.ToJson(v);
            Assert.That(json, Does.Contain("\"offset\":[3.0,-4.0]"));
            Assert.That(json, Does.Contain("\"scale\":[2.0,1000000.0]"));
            Assert.That(json, Does.Contain("\"rotation\":0.0"));
            Assert.That(json, Does.Contain("\"metallicFactor\":1,"), "other numbers are read by tinygltf as any number");
        }

        [Test]
        public void NumbersAreTheShortestTextThatReadsBackAsTheSameSingle()
        {
            GltfMaterialValues v = new GltfMaterialValues { Metallic = 0.1f, Roughness = 1f / 3f, AlphaCutoff = 0.3f };
            string json = GltfMaterialDocument.ToJson(v);
            Assert.That(json, Does.Contain("\"metallicFactor\":0.1,"));
            Assert.That(json, Does.Contain("\"roughnessFactor\":0.33333334}"));
            Assert.That(json, Does.Contain("\"alphaCutoff\":0.3,"));
        }

        [Test]
        public void TheWrapperIsLlsdBinaryWithTheViewersThreeKeys()
        {
            byte[] bytes = GltfMaterialDocument.ToAssetBytes(new GltfMaterialValues());
            Assert.That(Encoding.ASCII.GetString(bytes, 0, 18), Is.EqualTo("<? LLSD/Binary ?>\n"));
            Assert.That(bytes[18], Is.EqualTo((byte)'{'));
            Assert.That(bytes[bytes.Length - 1], Is.EqualTo((byte)'}'));
            OSDMap map = (OSDMap)OSDParser.DeserializeLLSDBinary(bytes);
            Assert.That(map["data"].AsString(), Is.EqualTo(GltfMaterialDocument.ToJson(new GltfMaterialValues())));
            Assert.That(GltfMaterialDocument.ToAssetBytes(new GltfMaterialValues()), Is.EqualTo(bytes), "the same values are the same bytes");
        }

        [Test]
        public void WhatIsWrittenIsAlwaysSomethingTheCheckerAccepts()
        {
            Random random = new Random(20261120);
            for (int i = 0; i < 300; i++)
            {
                GltfMaterialValues v = RandomMaterial(random, false);
                Assert.That(GltfMaterialDocument.TryReadAsset(GltfMaterialDocument.ToAssetBytes(v), out GltfMaterialValues back, out string reason), Is.True, reason);
                Assert.That(back, Is.EqualTo(v), "round trip " + i);
            }
        }

        // ---- sizes ----

        private static GltfMaterialValues RandomMaterial(Random random, bool longest)
        {
            GltfMaterialValues v = new GltfMaterialValues();
            for (int i = 0; i < 4; i++)
            {
                v.TextureIds[i] = random.Next(4) == 0 && !longest ? Guid.Empty : Guid.NewGuid();
                if (longest || random.Next(2) == 0)
                    v.Transforms[i] = new GltfTransformValues
                    {
                        OffsetX = RandomSigned(random, longest, 1e6f), OffsetY = RandomSigned(random, longest, 1e6f),
                        ScaleX = RandomSigned(random, longest, 1e6f), ScaleY = RandomSigned(random, longest, 1e6f),
                        Rotation = RandomSigned(random, longest, 1e6f),
                    };
            }
            for (int i = 0; i < 4; i++) v.BaseColor[i] = RandomUnit(random, longest);
            for (int i = 0; i < 3; i++) v.Emissive[i] = RandomUnit(random, longest);
            v.Metallic = RandomUnit(random, longest);
            v.Roughness = RandomUnit(random, longest);
            v.AlphaCutoff = RandomUnit(random, longest);
            v.AlphaMode = random.Next(3);
            v.DoubleSided = random.Next(2) == 0;
            return v;
        }

        private static float RandomUnit(Random random, bool longest)
        {
            return longest ? 1.1754944E-38f * 1.99999988f : (float)random.NextDouble();
        }

        private static float RandomSigned(Random random, bool longest, float max)
        {
            // the longest text a single can have is a tiny negative with a full mantissa: -1.9999999E-38 style, 14 characters
            return longest ? -1.1754944E-38f * 1.99999988f : (float)((random.NextDouble() * 2 - 1) * max);
        }

        [Test]
        public void TheCanonicalJsonOfAnyMaterialIsAtMostTwoThousandAndFortyEightBytes()
        {
            GltfMaterialValues worst = RandomMaterial(new Random(1), true);
            for (int i = 0; i < 4; i++)
                worst.TextureIds[i] = Guid.NewGuid();
            worst.OverrideAlphaMode = true;
            worst.OverrideDoubleSided = true;
            worst.Emissive[0] = 0.1f;
            int worstSize = Encoding.UTF8.GetByteCount(GltfMaterialDocument.ToJson(worst));
            TestContext.Out.WriteLine("canonical JSON of the worst material (every texture, every transform, every number at its longest text): " + worstSize + " bytes");
            Assert.That(worstSize, Is.LessThanOrEqualTo(GltfMaterialDocument.MaxCanonicalJsonBytes));
            Assert.That(worstSize, Is.GreaterThan(1500), "the test really is the worst case");

            Random random = new Random(7);
            int largest = 0;
            for (int i = 0; i < 3000; i++)
                largest = Math.Max(largest, Encoding.UTF8.GetByteCount(GltfMaterialDocument.ToJson(RandomMaterial(random, false))));
            Assert.That(largest, Is.LessThanOrEqualTo(GltfMaterialDocument.MaxCanonicalJsonBytes));
        }

        [Test]
        public void TheLargestAcceptedInputIsRewrittenWithinTheCanonicalLimit()
        {
            // The most the checker accepts: eight images, eight textures, a transform on every texture info with doubles at full precision. What it stores is the rewrite.
            string json = FirestormShapedJson(true, 8);
            Assert.That(Encoding.UTF8.GetByteCount(json), Is.LessThanOrEqualTo(8192), "a real document of the largest shape is within the input limit");
            Assert.That(GltfMaterialDocument.TryReadJson(json, out GltfMaterialValues v, out string reason), Is.True, reason);
            Assert.That(Encoding.UTF8.GetByteCount(GltfMaterialDocument.ToJson(v)), Is.LessThanOrEqualTo(GltfMaterialDocument.MaxCanonicalJsonBytes));
        }

        /// <summary>A document in the shape tinygltf writes for a material with every field and a transform on each of the five texture infos, every number a double widened from a single at its longest text.</summary>
        private static string FirestormShapedJson(bool longestNumbers, int imageCount)
        {
            string D(float f) { return ((double)f).ToString("R", CultureInfo.InvariantCulture); }
            float small = longestNumbers ? 1.1754944E-38f * 1.99999988f : 0.123456789f;
            string tr = "\"extensions\":{\"KHR_texture_transform\":{\"offset\":[" + D(-small) + "," + D(-small) + "],\"rotation\":" + D(-small) + ",\"scale\":[" + D(-small) + "," + D(-small) + "]}}";
            string images = string.Join(",", Enumerable.Range(0, imageCount).Select(i => "{\"uri\":\"" + Guid.NewGuid() + "\"}"));
            string textures = string.Join(",", Enumerable.Range(0, imageCount).Select(i => "{\"source\":" + i + "}"));
            return "{\"asset\":{\"version\":\"2.0\"},\"images\":[" + images + "],\"textures\":[" + textures + "],\"materials\":[{\"alphaCutoff\":" + D(small) + ",\"alphaMode\":\"MASK\",\"doubleSided\":true,"
                + "\"emissiveFactor\":[" + D(small) + "," + D(small) + "," + D(small) + "],\"emissiveTexture\":{\"index\":3," + tr + "},\"extras\":{\"override_alpha_mode\":true,\"override_double_sided\":true},"
                + "\"normalTexture\":{\"index\":1," + tr + "},\"occlusionTexture\":{\"index\":4," + tr + "},\"pbrMetallicRoughness\":{\"baseColorFactor\":[" + D(small) + "," + D(small) + "," + D(small) + "," + D(small) + "],"
                + "\"baseColorTexture\":{\"index\":0," + tr + "},\"metallicFactor\":" + D(small) + ",\"metallicRoughnessTexture\":{\"index\":2," + tr + "},\"roughnessFactor\":" + D(small) + "}}]}";
        }

        [Test]
        public void MeasureTheLargestDocumentsRealWritersMake()
        {
            // ADR 0042 open question 5: the input limit (8 KiB of JSON) must never refuse a real document. Measured here: the most LibreMetaverse writes (every texture, a transform on each, every number at its
            // longest text, written as the double the single widens to), and the same in the shape tinygltf writes. The numbers are printed for the report.
            AssetMaterial lm = new AssetMaterial();
            for (int i = 0; i < 4; i++)
            {
                lm.TextureIds[i] = UUID.Random();
                lm.SetTextureOffset(i, new Vector2(-1.1754944E-38f * 1.99999988f, -1.1754944E-38f * 1.99999988f));
                lm.SetTextureScale(i, new Vector2(-1.1754944E-38f * 1.99999988f, -1.1754944E-38f * 1.99999988f));
                lm.SetTextureRotation(i, -1.1754944E-38f * 1.99999988f);
            }
            lm.BaseColorFactor = new Color4(1.1754944E-38f * 1.99999988f, 1.1754944E-38f * 1.99999988f, 1.1754944E-38f * 1.99999988f, 1.1754944E-38f * 1.99999988f);
            lm.EmissiveFactor = new Vector3(1.1754944E-38f * 1.99999988f, 1.1754944E-38f * 1.99999988f, 1.1754944E-38f * 1.99999988f);
            lm.MetallicFactor = 1.1754944E-38f * 1.99999988f;
            lm.RoughnessFactor = 1.1754944E-38f * 1.99999988f;
            lm.AlphaCutoff = 1.1754944E-38f * 1.99999988f;
            lm.AlphaMode = GltfAlphaMode.Mask;
            lm.DoubleSided = true;
            string lmJson = lm.ToJson();
            string fsJson = FirestormShapedJson(true, 5);
            string fsTypical = FirestormShapedJson(false, 5);
            TestContext.Out.WriteLine("MEASURED largest JSON LibreMetaverse 3.3.0 writes (4 textures, 4 transforms, longest numbers): " + Encoding.UTF8.GetByteCount(lmJson) + " bytes");
            TestContext.Out.WriteLine("MEASURED Firestorm-shaped JSON, every field, a transform on all five texture infos, doubles widened from the longest singles: " + Encoding.UTF8.GetByteCount(fsJson) + " bytes");
            TestContext.Out.WriteLine("MEASURED the same with ordinary numbers (0.123456789f): " + Encoding.UTF8.GetByteCount(fsTypical) + " bytes");
            Assert.That(Encoding.UTF8.GetByteCount(lmJson), Is.LessThan(8192));
            Assert.That(Encoding.UTF8.GetByteCount(fsJson), Is.LessThan(8192));
            Assert.That(GltfMaterialDocument.TryReadJson(lmJson, out _, out string reason), Is.True, reason);
            Assert.That(GltfMaterialDocument.TryReadJson(fsJson, out _, out reason), Is.True, reason);
        }

        [Test]
        public void AReasonNeverCarriesTheInput()
        {
            string secret = "SecretValue12345";
            string[] inputs =
            {
                "{\"asset\":{\"version\":\"2.0\"},\"images\":[{\"uri\":\"http://" + secret + ".example/x.png\"}],\"textures\":[{\"source\":0}]}",
                "{\"asset\":{\"version\":\"2.0\"},\"" + secret + "\":[1,2,",
                "{\"asset\":{\"version\":\"2.0\"},\"materials\":[{\"alphaMode\":\"" + secret + "\",\"doubleSided\":\"" + secret + "\"}]}",
                "{\"asset\":{\"version\":\"2.0\"},\"meshes\":[\"" + secret + "\"]}",
            };
            foreach (string input in inputs)
            {
                if (GltfMaterialDocument.TryReadJson(input, out _, out string reason))
                    continue;
                Assert.That(reason, Does.Not.Contain(secret));
            }
            Assert.That(GltfMaterialDocument.TryReadAsset(Wrap(inputs[0], version: secret), out _, out string wrapperReason), Is.False);
            Assert.That(wrapperReason, Does.Not.Contain(secret));
        }
    }
}

using System;
using System.IO;
using System.Linq;
using Chattel;
using Halcyon.Configuration;
using Halcyon.Framework.Materials;
using Halcyon.Simulator.Tests.Metrics;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// The blank material, the default asset the viewers name by a constant of their own (<c>BLANK_MATERIAL_ASSET_ID</c>; handoff brief 17 stage b, ADR 0042 point 3): the shipped file is what the code
    /// writes (<c>HALCYON_UPDATE_MATERIAL_ASSETS=1</c> rewrites it, as <c>HALCYON_UPDATE_ENVIRONMENT_ASSETS=1</c> does the environment's), it passes the checker, the asset set is listed in
    /// <c>AssetSets.xml</c>, and loading the set stores it. A default asset set that holds a material that fails the check is not stored either.
    /// </summary>
    [TestFixture]
    public class BlankMaterialAssetSetTests
    {
        private const string BlankId = "968cbad0-4dad-d64e-71b5-72bf13ad051a";

        private static string AssetsRoot()
        {
            return Path.Combine(MetricsCatalog.RepositoryRoot(), "bin", "assets");
        }

        private static string SetDirectory()
        {
            return Path.Combine(AssetsRoot(), "MaterialsAssetSet");
        }

        [Test]
        public void TheIdIsTheViewersConstant()
        {
            // Pinned on purpose: an item the viewer makes with a null asset id, and a picker's "blank", name this asset in every later build.
            Assert.That(GltfMaterialDocument.BlankAssetId.ToString(), Is.EqualTo(BlankId));
        }

        [Test]
        public void TheShippedFileIsWhatTheCodeWritesAndPassesTheChecker()
        {
            string file = Path.Combine(SetDirectory(), "blank-material.llsd");
            byte[] written = GltfMaterialDocument.ToAssetBytes(GltfMaterialValues.Default());
            if (Environment.GetEnvironmentVariable("HALCYON_UPDATE_MATERIAL_ASSETS") == "1")
            {
                Directory.CreateDirectory(SetDirectory());
                File.WriteAllBytes(file, written);
            }

            byte[] shipped = File.ReadAllBytes(file);
            Assert.That(shipped, Is.EqualTo(written), "the file differs from what GltfMaterialDocument writes (HALCYON_UPDATE_MATERIAL_ASSETS=1 rewrites it, and a changed default needs a new id: a store never replaces an asset)");
            Assert.That(GltfMaterialDocument.TryReadAsset(shipped, out GltfMaterialValues values, out string reason), Is.True, reason);
            Assert.That(values, Is.EqualTo(GltfMaterialValues.Default()), "it is the blank material");
        }

        [Test]
        public void TheSetFileNamesTheViewersIdAndTheListLoadsTheSet()
        {
            ConfigSource set = SectionXmlFile.Read(Path.Combine(SetDirectory(), "MaterialsAssetSet.xml"));
            Assert.That(set.Configs.Count, Is.EqualTo(1));
            IConfig blank = set.Configs[0];
            Assert.That(blank.GetString("assetID", ""), Is.EqualTo(BlankId));
            Assert.That(blank.GetInt("assetType", 0), Is.EqualTo(57));
            Assert.That(blank.GetString("fileName", ""), Is.EqualTo("blank-material.llsd"));

            ConfigSource list = SectionXmlFile.Read(Path.Combine(AssetsRoot(), "AssetSets.xml"));
            Assert.That(Enumerable.Range(0, list.Configs.Count).Select(i => list.Configs[i].GetString("file", "")), Does.Contain("MaterialsAssetSet/MaterialsAssetSet.xml"));
        }

        private string m_directory;

        [SetUp]
        public void SetUp()
        {
            m_directory = Path.Combine(Path.GetTempPath(), "halcyon-materialset-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(m_directory, "store"));
        }

        [TearDown]
        public void TearDown()
        {
            try { Directory.Delete(m_directory, true); } catch (IOException) { }
        }

        private string ListOf(params string[] sets)
        {
            string path = Path.Combine(m_directory, "AssetSets.xml");
            File.WriteAllText(path, "<Nini>" + string.Concat(sets.Select((s, i) => "<Section Name=\"set " + i + "\"><Key Name=\"file\" Value=\"" + s + "\"/></Section>")) + "</Nini>");
            return path;
        }

        [Test]
        public void LoadingTheSetStoresTheBlankMaterialAtStart()
        {
            string target = Path.Combine(m_directory, "MaterialsAssetSet");
            Directory.CreateDirectory(target);
            foreach (string file in Directory.GetFiles(SetDirectory()))
                File.Copy(file, Path.Combine(target, Path.GetFileName(file)));
            AssetStore store = new AssetStore(new ChattelConfiguration(Path.Combine(m_directory, "store")));

            store.LoadDefaultAssets(ListOf("MaterialsAssetSet/MaterialsAssetSet.xml"));

            AssetBase blank = store.GetAsset(GltfMaterialDocument.BlankAssetId, AssetRequestInfo.InternalRequest());
            Assert.That(blank, Is.Not.Null, "stored at start");
            Assert.That(blank.Type, Is.EqualTo((sbyte)AssetType.Material));
            Assert.That(blank.Data, Is.EqualTo(GltfMaterialDocument.ToAssetBytes(GltfMaterialValues.Default())));
        }

        [Test]
        public void ADefaultAssetSetThatHoldsAPassingMaterialStoresTheRewriteNotTheFile()
        {
            string target = Path.Combine(m_directory, "OddSet");
            Directory.CreateDirectory(target);
            string id = UUID.Random().ToString();
            File.WriteAllText(Path.Combine(target, "OddSet.xml"),
                "<Nini><Section Name=\"odd material\"><Key Name=\"assetID\" Value=\"" + id + "\"/><Key Name=\"name\" Value=\"odd\"/><Key Name=\"assetType\" Value=\"57\"/><Key Name=\"fileName\" Value=\"odd.llsd\"/></Section></Nini>");
            byte[] file = System.Text.Encoding.UTF8.GetBytes("<? llsd/notation ?>\n{'version':'1.0','type':'GLTF 2.0','data':'{\"asset\":{\"version\":\"2.0\",\"generator\":\"a tool\"},\"materials\":[{\"name\":\"mine\",\"pbrMetallicRoughness\":{\"metallicFactor\":0.25}}]}'}");
            Assert.That(GltfMaterialDocument.TryReadAsset(file, out GltfMaterialValues values, out string reason), Is.True, reason);
            File.WriteAllBytes(Path.Combine(target, "odd.llsd"), file);
            AssetStore store = new AssetStore(new ChattelConfiguration(Path.Combine(m_directory, "store")));

            store.LoadDefaultAssets(ListOf("OddSet/OddSet.xml"));

            AssetBase stored = store.GetAsset(new UUID(id), AssetRequestInfo.InternalRequest());
            Assert.That(stored, Is.Not.Null);
            Assert.That(stored.Data, Is.EqualTo(GltfMaterialDocument.ToAssetBytes(values)), "the same rule as every path: Halcyon's rewrite, not the operator's file");
        }

        [Test]
        public void ADefaultAssetSetThatHoldsAHostileMaterialIsNotStoredOnTheWayInEither()
        {
            // The operator's own file, but the rule is one rule (ADR 0042 point 3: every path that stores a type 57 asset goes through the check).
            string target = Path.Combine(m_directory, "BadSet");
            Directory.CreateDirectory(target);
            string badId = UUID.Random().ToString();
            File.WriteAllText(Path.Combine(target, "BadSet.xml"),
                "<Nini><Section Name=\"bad material\"><Key Name=\"assetID\" Value=\"" + badId + "\"/><Key Name=\"name\" Value=\"bad\"/><Key Name=\"assetType\" Value=\"57\"/><Key Name=\"fileName\" Value=\"bad.llsd\"/></Section></Nini>");
            File.WriteAllText(Path.Combine(target, "bad.llsd"), "<? llsd/notation ?>\n{'version':'1.1','type':'GLTF 2.0','data':'{\"images\":[{\"uri\":\"http://example.com/x.png\"}]}'}");
            AssetStore store = new AssetStore(new ChattelConfiguration(Path.Combine(m_directory, "store")));

            store.LoadDefaultAssets(ListOf("BadSet/BadSet.xml"));

            Assert.That(store.GetAsset(new UUID(badId), AssetRequestInfo.InternalRequest()), Is.Null);
        }
    }
}

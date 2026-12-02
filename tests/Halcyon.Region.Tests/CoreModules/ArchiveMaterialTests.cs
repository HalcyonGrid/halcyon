using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.Configuration;
using Halcyon.Framework;
using Halcyon.Framework.Materials;
using Halcyon.Framework.Serialization;
using Halcyon.Region.CoreModules.World.Archiver;
using Halcyon.Region.CoreModules.World.Serializer;
using Halcyon.Region.CoreModules.World.Terrain;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests.CoreModules
{
    /// <summary>
    /// PBR materials in a region archive (handoff brief 17 stage b, ADR 0042 point 6; <c>ArchiveEnvironmentTests</c> is the model): a save carries each face's material asset, the textures that asset names and the textures
    /// the overrides name; a load puts the faces and overrides back as saved; a material asset that fails the check is not stored and the rest of the load goes on.
    /// </summary>
    [TestFixture]
    public class ArchiveMaterialTests
    {
        private static readonly UUID Material1 = new UUID("aaaaaaaa-0000-4000-8000-000000000001");
        private static readonly UUID Material2 = new UUID("aaaaaaaa-0000-4000-8000-000000000002");
        private static readonly UUID BaseTex = new UUID("bbbbbbbb-0000-4000-8000-000000000001");
        private static readonly UUID NormalTex = new UUID("bbbbbbbb-0000-4000-8000-000000000002");
        private static readonly UUID OverrideEmissive = new UUID("bbbbbbbb-0000-4000-8000-000000000003");
        private static readonly UUID OverrideBase = new UUID("bbbbbbbb-0000-4000-8000-000000000004");
        private static readonly UUID Unrelated = new UUID("bbbbbbbb-0000-4000-8000-000000000005");
        private static readonly UUID ContentsTex = new UUID("bbbbbbbb-0000-4000-8000-000000000006");

        /// <summary>The estate module a load tells about the region's settings: it does nothing (an archive load needs one registered).</summary>
        private sealed class QuietEstateModule : IEstateModule
        {
            public string Name { get { return "Quiet estate module"; } }
            public bool IsSharedModule { get { return false; } }
            public void Initialize(Scene scene, IConfigSource source) { }
            public void PostInitialize() { }
            public void Close() { }
            public uint GetRegionFlags() { return 0; }
            public bool IsManager(UUID avatarID) { return false; }
            public void sendRegionHandshakeToAll() { }
            public void sendRegionInfoPacketToAll() { }
            public EstateResult EstateBanUser(UUID user, bool isBanned) { return EstateResult.Success; }
            public EstateResult EstateAllowUser(UUID user, bool isAllowed) { return EstateResult.Success; }
            public EstateResult EstateAllowGroup(UUID group, bool isAllowed) { return EstateResult.Success; }
            public EstateResult EstateQueryBannedUser(UUID user) { return EstateResult.Success; }
            public EstateResult EstateQueryAllowedUser(UUID user) { return EstateResult.Success; }
            public EstateResult EstateQueryAllowedGroup(UUID group) { return EstateResult.Success; }
        }

        private readonly IConfigSource m_config = CreateConfig();
        private Scene m_scene;
        private ArchiverModule m_archiver;
        private string m_dir;

        private static IConfigSource CreateConfig()
        {
            ConfigSource config = new ConfigSource();
            config.AddConfig("Startup");
            return config;
        }

        [SetUp]
        public void SetUp()
        {
            m_dir = Path.Combine(Path.GetTempPath(), "halcyon-archiver-pbr-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(m_dir);
            m_scene = SceneHelper.CreateFullScene(9268, 1000, 1000);
            TerrainModule terrain = new TerrainModule();
            terrain.Initialize(m_config);
            terrain.AddRegion(m_scene);
            new SerializerModule().Initialize(m_scene, m_config);
            m_scene.RegisterModuleInterface<IEstateModule>(new QuietEstateModule());
            m_archiver = new ArchiverModule();
            m_archiver.Initialize(m_scene, m_config);
        }

        [TearDown]
        public void TearDown()
        {
            m_archiver.Close();
            SceneHelper.TearDownScene(m_scene);
            if (Directory.Exists(m_dir))
                Directory.Delete(m_dir, true);
        }

        private string PathOf(string name) { return Path.Combine(m_dir, name); }

        private AssetStore Store { get { return m_scene.CommsManager.AssetCache; } }

        private static byte[] MaterialBytes(params UUID[] textures)
        {
            GltfMaterialValues values = new GltfMaterialValues { Roughness = 0.25f };
            for (int i = 0; i < textures.Length; i++)
                values.TextureIds[i] = textures[i].Guid;
            return GltfMaterialDocument.ToAssetBytes(values);
        }

        private void StoreAsset(UUID id, AssetType type, byte[] data)
        {
            AssetBase asset = new AssetBase(id, "a " + type);
            asset.Type = (sbyte)type;
            asset.Data = data;
            Store.AddAsset(asset, AssetRequestInfo.InternalRequest());
        }

        private SceneObjectGroup PbrObject(string name)
        {
            SceneObjectPart part = new SceneObjectPart(UUID.Zero, PrimitiveBaseShape.CreateBox(), new Vector3(100, 100, 30), Quaternion.Identity, Vector3.Zero, false) { Name = name };
            SceneObjectGroup group = new SceneObjectGroup(part);
            part.Shape.SetGltfMaterial(0, Material1);
            part.Shape.SetGltfMaterial(2, Material1);
            part.Shape.RenderMaterials.SetOverride(new GltfOverride { Face = 1, Metallic = 0.5f, EmissiveTexture = OverrideEmissive.Guid });
            part.Shape.RenderMaterials.SetOverride(new GltfOverride { Face = 2, BaseColorTexture = GltfOverride.OverrideToNoTexture, Roughness = 0.1f });
            part.Shape.RenderMaterials.SetOverride(new GltfOverride { Face = 3, BaseColorTexture = OverrideBase.Guid, DoubleSided = true });
            m_scene.AddNewSceneObject(group, false);
            return group;
        }

        private void StoreTheAssets()
        {
            StoreAsset(Material1, AssetType.Material, MaterialBytes(BaseTex, NormalTex));
            foreach (UUID t in new[] { BaseTex, NormalTex, OverrideEmissive, OverrideBase, Unrelated, ContentsTex })
                StoreAsset(t, AssetType.Texture, new byte[] { 1, 2, 3, 4 });
        }

        private static string Entry(UUID id, AssetType type)
        {
            return ArchiveConstants.ASSETS_PATH + id + ArchiveConstants.ASSET_TYPE_TO_EXTENSION[(sbyte)type];
        }

        private string[] Entries(string name)
        {
            using (Stream stream = new GZipStream(File.OpenRead(PathOf(name)), CompressionMode.Decompress))
            {
                TarArchiveReader tar = new TarArchiveReader(stream);
                List<string> names = new List<string>();
                while (tar.ReadEntry(out string path, out TarArchiveReader.TarEntryType type) != null)
                    names.Add(path);
                return names.ToArray();
            }
        }

        private ArchiveLoadResult Load(string name)
        {
            return m_archiver.LoadArchive(PathOf(name), false, false, null, CancellationToken.None, () => true, null, ArchiveLimits.Default);
        }

        [Test]
        public void AMaterialAssetHasAFileExtensionInBothDirections()
        {
            Assert.That(ArchiveConstants.ASSET_TYPE_TO_EXTENSION.ContainsKey((sbyte)AssetType.Material), Is.True, "or it cannot be written");
            string extension = ArchiveConstants.ASSET_TYPE_TO_EXTENSION[(sbyte)AssetType.Material];
            Assert.That(extension, Is.EqualTo("_material.llsd"));
            Assert.That(ArchiveConstants.EXTENSION_TO_ASSET_TYPE[extension], Is.EqualTo((sbyte)AssetType.Material), "and read back by it");
        }

        [Test]
        public async Task ASaveCarriesTheMaterialAssetAndTheTexturesTheMaterialAndTheOverridesName()
        {
            StoreTheAssets();
            PbrObject("pbr box");

            ArchiveSaveResult result = await m_archiver.SaveArchiveAsync(PathOf("pbr.oar"), true, null, false, CancellationToken.None);

            string[] entries = Entries("pbr.oar");
            Assert.That(entries, Does.Contain(Entry(Material1, AssetType.Material)), "the face's material");
            Assert.That(entries, Does.Contain(Entry(BaseTex, AssetType.Texture)), "a texture inside the material asset");
            Assert.That(entries, Does.Contain(Entry(NormalTex, AssetType.Texture)));
            Assert.That(entries, Does.Contain(Entry(OverrideEmissive, AssetType.Texture)), "a texture an override names");
            Assert.That(entries, Does.Contain(Entry(OverrideBase, AssetType.Texture)));
            Assert.That(entries, Does.Not.Contain(Entry(Unrelated, AssetType.Texture)), "what nothing names is not carried");
            Assert.That(entries.Any(e => e.Contains("ffffffff-ffff-ffff-ffff-ffffffffffff")), Is.False, "the override-to-no-texture id names no asset");
        }

        [Test]
        public async Task LoadedBackTheFacesAndOverridesAreAsSaved()
        {
            StoreTheAssets();
            SceneObjectGroup group = PbrObject("pbr box");
            GltfFaceMaterial[] facesBefore = group.RootPart.Shape.GltfMaterials.ToArray();
            RenderMaterials overridesBefore = group.RootPart.Shape.RenderMaterials.Copy();
            await m_archiver.SaveArchiveAsync(PathOf("pbr.oar"), true, null, false, CancellationToken.None);
            m_scene.DeleteSceneObject(group, false);
            Assert.That(m_scene.GetSceneObjectPart("pbr box"), Is.Null);

            ArchiveLoadResult result = Load("pbr.oar");

            Assert.That(result.Failed, Is.False);
            SceneObjectPart back = m_scene.GetSceneObjectPart("pbr box");
            Assert.That(back, Is.Not.Null, "the object came back");
            Assert.That(back.Shape.GltfMaterials.Select(m => (m.Face, m.Asset)), Is.EqualTo(facesBefore.Select(m => (m.Face, m.Asset))));
            Assert.That(back.Shape.RenderMaterials.GetOverrides(), Is.EqualTo(overridesBefore.GetOverrides()));
            Assert.That(back.Shape.RenderMaterials.GetOverrides().Count, Is.EqualTo(3));
        }

        /// <summary>A copy of an archive with extra asset entries written after everything else.</summary>
        private void WithAssets(string from, string to, params (string Path, byte[] Data)[] extra)
        {
            using (Stream input = new GZipStream(File.OpenRead(PathOf(from)), CompressionMode.Decompress))
            using (Stream output = new GZipStream(new FileStream(PathOf(to), FileMode.Create), CompressionMode.Compress))
            {
                TarArchiveReader reader = new TarArchiveReader(input);
                TarArchiveWriter writer = new TarArchiveWriter(output);
                byte[] data;
                while ((data = reader.ReadEntry(out string path, out TarArchiveReader.TarEntryType type)) != null)
                {
                    if (type == TarArchiveReader.TarEntryType.TYPE_NORMAL_FILE)
                        writer.WriteFile(path, data);
                }
                foreach ((string path, byte[] data2) in extra)
                    writer.WriteFile(path, data2);
                writer.Close();
            }
        }

        private static byte[] HostileMaterial()
        {
            // a wrapper in notation holding a glTF whose image is an embedded data URI
            return System.Text.Encoding.UTF8.GetBytes("<? llsd/notation ?>\n{'version':'1.1','type':'GLTF 2.0','data':'{\"asset\":{\"version\":\"2.0\"},\"images\":[{\"uri\":\"data:image/png;base64,AAAA\"}],\"textures\":[{\"source\":0}],\"materials\":[{\"normalTexture\":{\"index\":0}}]}'}");
        }

        [Test]
        public async Task AnArchiveHoldingAHostileMaterialAssetLoadsTheRestAndStoresNotThatOne()
        {
            StoreTheAssets();
            SceneObjectGroup group = PbrObject("pbr box");
            await m_archiver.SaveArchiveAsync(PathOf("pbr.oar"), true, null, false, CancellationToken.None);
            UUID hostile = UUID.Random();
            byte[] goodBytes = MaterialBytes(OverrideBase);
            WithAssets("pbr.oar", "mixed.oar", (Entry(hostile, AssetType.Material), HostileMaterial()), (Entry(Material2, AssetType.Material), goodBytes));
            m_scene.DeleteSceneObject(group, false);

            ArchiveLoadResult result = Load("mixed.oar");

            Assert.That(result.Failed, Is.False, "the load goes on");
            Assert.That(m_scene.GetSceneObjectPart("pbr box"), Is.Not.Null, "the objects are loaded");
            Assert.That(Store.GetAsset(hostile, AssetRequestInfo.InternalRequest()), Is.Null, "the hostile material is not stored");
            AssetBase stored = Store.GetAsset(Material2, AssetRequestInfo.InternalRequest());
            Assert.That(stored, Is.Not.Null, "a good material in the same archive is");
            Assert.That(stored.Data, Is.EqualTo(goodBytes));
        }

        [Test]
        public async Task AnArchiveHoldingAPassingMaterialThatIsNotHalcyonsFormStoresItCanonical()
        {
            StoreTheAssets();
            SceneObjectGroup group = PbrObject("pbr box");
            await m_archiver.SaveArchiveAsync(PathOf("pbr.oar"), true, null, false, CancellationToken.None);
            byte[] odd = System.Text.Encoding.UTF8.GetBytes("<? llsd/notation ?>\n{'version':'1.0','type':'GLTF 2.0','data':'{\"asset\":{\"version\":\"2.0\",\"generator\":\"a tool\"},\"materials\":[{\"name\":\"mine\",\"pbrMetallicRoughness\":{\"metallicFactor\":0.25}}]}'}");
            Assert.That(GltfMaterialDocument.TryReadAsset(odd, out GltfMaterialValues values, out string reason), Is.True, reason);
            WithAssets("pbr.oar", "odd.oar", (Entry(Material2, AssetType.Material), odd));
            m_scene.DeleteSceneObject(group, false);

            Load("odd.oar");

            AssetBase stored = Store.GetAsset(Material2, AssetRequestInfo.InternalRequest());
            Assert.That(stored, Is.Not.Null);
            Assert.That(stored.Data, Is.EqualTo(GltfMaterialDocument.ToAssetBytes(values)), "an archive's material is stored as Halcyon's rewrite, under its own id");
        }

        [Test]
        public async Task AMaterialInAnObjectsContentsIsCarriedWithItsTextures()
        {
            StoreTheAssets();
            StoreAsset(Material2, AssetType.Material, MaterialBytes(ContentsTex));
            SceneObjectPart part = new SceneObjectPart(UUID.Zero, PrimitiveBaseShape.CreateBox(), new Vector3(100, 100, 30), Quaternion.Identity, Vector3.Zero, false) { Name = "holder" };
            part.Inventory.AddInventoryItem(new TaskInventoryItem { ItemID = UUID.Random(), AssetID = Material2, Name = "a material", Type = (int)AssetType.Material, InvType = (int)InventoryType.Unknown, ParentID = part.UUID, ParentPartID = part.UUID, OwnerID = part.OwnerID }, false, false);
            m_scene.AddNewSceneObject(new SceneObjectGroup(part), false);

            await m_archiver.SaveArchiveAsync(PathOf("contents.oar"), true, null, false, CancellationToken.None);

            string[] entries = Entries("contents.oar");
            Assert.That(entries, Does.Contain(Entry(Material2, AssetType.Material)), "the item's asset");
            Assert.That(entries, Does.Contain(Entry(ContentsTex, AssetType.Texture)), "and the texture inside it");
        }

        [Test]
        public async Task AMaterialTheStoreDoesNotHoldAddsNothingMoreAndFailsNothing()
        {
            // The face names an asset that is not stored (a material from before the check, deleted, or on another grid): the id is carried as any missing asset is, no texture follows, nothing throws.
            StoreAsset(BaseTex, AssetType.Texture, new byte[] { 1, 2, 3, 4 });
            PbrObject("pbr box");

            ArchiveSaveResult result = await m_archiver.SaveArchiveAsync(PathOf("missing.oar"), true, null, false, CancellationToken.None);

            string[] entries = Entries("missing.oar");
            Assert.That(entries.Any(e => e.StartsWith(ArchiveConstants.OBJECTS_PATH)), Is.True, "the object is still written");
            Assert.That(entries, Does.Not.Contain(Entry(BaseTex, AssetType.Texture)), "nothing names it: the material that would is not there");
            Assert.That(entries, Does.Not.Contain(Entry(Material1, AssetType.Material)));
        }
    }
}

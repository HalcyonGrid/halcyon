using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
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
using LibreMetaverse.StructuredData;
using NUnit.Framework;

namespace Halcyon.Region.Tests.CoreModules
{
    /// <summary>
    /// A region's terrain PBR materials in an archive (handoff brief 61 stage T4, ADR 0043 point 9; <c>ArchiveMaterialTests</c> is the model): written as its own entry only when the region has a set or
    /// an override, with the assets of the four materials, the textures inside them and those each override names; read back checked whole, the first entry only, a bad entry left out with the load
    /// going on, a merge load leaving it, a filtered load holding it to the whitelist, and an archive with no entry clearing the set when it replaces the region's settings.
    /// </summary>
    [TestFixture]
    public class ArchiveTerrainMaterialsTests
    {
        private static readonly UUID[] Materials =
        {
            new UUID("cccccccc-0000-4000-8000-000000000001"), new UUID("cccccccc-0000-4000-8000-000000000002"),
            new UUID("cccccccc-0000-4000-8000-000000000003"), new UUID("cccccccc-0000-4000-8000-000000000004"),
        };
        private static readonly UUID InsideTexture = new UUID("dddddddd-0000-4000-8000-000000000001");
        private static readonly UUID OverrideTexture = new UUID("dddddddd-0000-4000-8000-000000000002");
        private static readonly UUID Unrelated = new UUID("dddddddd-0000-4000-8000-000000000003");

        private sealed class CountingEstateModule : IEstateModule
        {
            public int Handshakes;
            public string Name { get { return "Counting estate module"; } }
            public bool IsSharedModule { get { return false; } }
            public void Initialize(Scene scene, IConfigSource source) { }
            public void PostInitialize() { }
            public void Close() { }
            public uint GetRegionFlags() { return 0; }
            public bool IsManager(UUID avatarID) { return false; }
            public void sendRegionHandshakeToAll() { Handshakes++; }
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
        private CountingEstateModule m_estate;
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
            m_dir = Path.Combine(Path.GetTempPath(), "halcyon-archiver-terrain-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(m_dir);
            m_scene = SceneHelper.CreateFullScene(9269, 1000, 1000, UUID.Random(), "Terrain Archive Region");
            TerrainModule terrain = new TerrainModule();
            terrain.Initialize(m_config);
            terrain.AddRegion(m_scene);
            new SerializerModule().Initialize(m_scene, m_config);
            m_estate = new CountingEstateModule();
            m_scene.RegisterModuleInterface<IEstateModule>(m_estate);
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
            AssetBase asset = new AssetBase(id, "a " + type) { Type = (sbyte)type, Data = data };
            Store.AddAsset(asset, AssetRequestInfo.InternalRequest());
        }

        private void StoreTheAssets()
        {
            StoreAsset(Materials[0], AssetType.Material, MaterialBytes(InsideTexture));
            for (int i = 1; i < 4; i++)
                StoreAsset(Materials[i], AssetType.Material, MaterialBytes());
            foreach (UUID t in new[] { InsideTexture, OverrideTexture, Unrelated })
                StoreAsset(t, AssetType.Texture, new byte[] { 1, 2, 3, 4 });
        }

        private static List<GltfOverride> TwoOverrides()
        {
            return new List<GltfOverride>
            {
                new GltfOverride { Face = 0, BaseColorTransform = new GltfTextureTransform { Scale = new[] { 2f, 3f }, Rotation = 0.5f } },
                new GltfOverride { Face = 2, Roughness = 0.75f, BaseColorTexture = OverrideTexture.Guid },
            };
        }

        private void MakeSet()
        {
            StoreTheAssets();
            Assert.That(m_scene.TerrainMaterials.Replace((UUID[])Materials.Clone(), TwoOverrides()), Is.EqualTo(TerrainChange.Changed));
        }

        private static string Entry(UUID id, AssetType type)
        {
            return ArchiveConstants.ASSETS_PATH + id + ArchiveConstants.ASSET_TYPE_TO_EXTENSION[(sbyte)type];
        }

        private string TerrainEntryPath { get { return ArchiveConstants.TERRAIN_MATERIALS_PATH + m_scene.RegionInfo.RegionName + ".xml"; } }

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

        private byte[] EntryData(string name, string path)
        {
            using (Stream stream = new GZipStream(File.OpenRead(PathOf(name)), CompressionMode.Decompress))
            {
                TarArchiveReader tar = new TarArchiveReader(stream);
                byte[] data;
                while ((data = tar.ReadEntry(out string entry, out TarArchiveReader.TarEntryType type)) != null)
                {
                    if (entry == path)
                        return data;
                }
                return null;
            }
        }

        /// <summary>A copy of an archive with every terrain-materials entry removed and these written in their place.</summary>
        private void WithTerrainEntries(string from, string to, params byte[][] entries)
        {
            using (Stream input = new GZipStream(File.OpenRead(PathOf(from)), CompressionMode.Decompress))
            using (Stream output = new GZipStream(new FileStream(PathOf(to), FileMode.Create), CompressionMode.Compress))
            {
                TarArchiveReader reader = new TarArchiveReader(input);
                TarArchiveWriter writer = new TarArchiveWriter(output);
                byte[] data;
                while ((data = reader.ReadEntry(out string path, out TarArchiveReader.TarEntryType type)) != null)
                {
                    if (type == TarArchiveReader.TarEntryType.TYPE_NORMAL_FILE && !path.StartsWith(ArchiveConstants.TERRAIN_MATERIALS_PATH, StringComparison.Ordinal))
                        writer.WriteFile(path, data);
                }
                for (int i = 0; i < entries.Length; i++)
                    writer.WriteFile(ArchiveConstants.TERRAIN_MATERIALS_PATH + "entry" + i + ".xml", entries[i]);
                writer.Close();
            }
        }

        private static byte[] Text(string text) { return Encoding.UTF8.GetBytes(text); }

        private static byte[] EntryFor(IEnumerable<UUID> materials, params OSDMap[] overrides)
        {
            OSDArray ids = new OSDArray();
            foreach (UUID id in materials)
                ids.Add(OSD.FromUUID(id));
            OSDArray maps = new OSDArray();
            foreach (OSDMap map in overrides)
                maps.Add(map);
            return Text(OSDParser.SerializeLLSDXmlString(new OSDMap { ["materials"] = ids, ["overrides"] = maps }));
        }

        private static OSDMap[] FourEmpty() { return new[] { new OSDMap(), new OSDMap(), new OSDMap(), new OSDMap() }; }

        private ArchiveLoadResult Load(string name, HashSet<UUID> allowed = null)
        {
            return m_archiver.LoadArchive(PathOf(name), false, false, allowed, CancellationToken.None, () => true, null, ArchiveLimits.Default);
        }

        private ArchiveLoadResult LoadMerge(string name)
        {
            ArchiveReadRequest request = new ArchiveReadRequest(m_config, m_scene, PathOf(name), true, Guid.Empty, false, false, 0);
            request.Configure(CancellationToken.None, () => true, null, ArchiveLimits.Default);
            return request.Load(null);
        }

        // ---- save

        [Test]
        public async Task ARegionWithASetWritesItsOwnEntryAndTheAssetsItNames()
        {
            MakeSet();

            await m_archiver.SaveArchiveAsync(PathOf("set.oar"), true, null, false, CancellationToken.None);

            string[] entries = Entries("set.oar");
            Assert.That(entries, Does.Contain(TerrainEntryPath));
            foreach (UUID material in Materials)
                Assert.That(entries, Does.Contain(Entry(material, AssetType.Material)), "a terrain material");
            Assert.That(entries, Does.Contain(Entry(InsideTexture, AssetType.Texture)), "a texture inside a material");
            Assert.That(entries, Does.Contain(Entry(OverrideTexture, AssetType.Texture)), "a texture an override names");
            Assert.That(entries, Does.Not.Contain(Entry(Unrelated, AssetType.Texture)));
        }

        [Test]
        public async Task ARegionWithNeitherASetNorAnOverrideWritesNoEntry()
        {
            StoreTheAssets();

            await m_archiver.SaveArchiveAsync(PathOf("none.oar"), true, null, false, CancellationToken.None);

            Assert.That(Entries("none.oar").Any(e => e.StartsWith(ArchiveConstants.TERRAIN_MATERIALS_PATH, StringComparison.Ordinal)), Is.False);
        }

        [Test]
        public async Task ARegionWithOnlyOverridesWritesAnEntryWithNoMaterials()
        {
            StoreTheAssets();
            m_scene.TerrainMaterials.SetOverrides(TwoOverrides());

            await m_archiver.SaveArchiveAsync(PathOf("overrides.oar"), true, null, false, CancellationToken.None);

            byte[] data = EntryData("overrides.oar", TerrainEntryPath);
            Assert.That(data, Is.Not.Null);
            Assert.That(TerrainMaterialArchive.TryRead(data, out UUID[] materials, out List<GltfOverride> overrides, out string reason), Is.True, reason);
            Assert.That(materials, Is.Null);
            Assert.That(overrides, Has.Count.EqualTo(2));
            Assert.That(Entries("overrides.oar"), Does.Contain(Entry(OverrideTexture, AssetType.Texture)));
        }

        [Test]
        public async Task TheEntryIsTheCapabilitysShapeAndIsSmall()
        {
            MakeSet();

            await m_archiver.SaveArchiveAsync(PathOf("set.oar"), true, null, false, CancellationToken.None);

            byte[] data = EntryData("set.oar", TerrainEntryPath);
            OSDMap map = (OSDMap)OSDParser.DeserializeLLSDXml(Encoding.UTF8.GetString(data));
            Assert.That(((OSDArray)map["materials"]).Select(o => o.AsUUID()), Is.EqualTo(Materials));
            Assert.That(((OSDArray)map["overrides"]).Count, Is.EqualTo(4));
            Assert.That(data.Length, Is.LessThan(TerrainMaterialArchive.MaxEntryBytes));
        }

        // ---- load

        [Test]
        public async Task ASetAndItsOverridesComeBackOnAnEmptyRegionAndTheAgentsAreTold()
        {
            MakeSet();
            List<GltfOverride> before = m_scene.TerrainMaterials.Overrides();
            await m_archiver.SaveArchiveAsync(PathOf("set.oar"), true, null, false, CancellationToken.None);
            m_scene.TerrainMaterials.Clear();
            int handshakes = m_estate.Handshakes;

            ArchiveLoadResult result = Load("set.oar");

            Assert.That(result.Failed, Is.False);
            Assert.That(m_scene.TerrainMaterials.Ids(), Is.EqualTo(Materials));
            Assert.That(m_scene.TerrainMaterials.Overrides(), Is.EqualTo(before));
            Assert.That(m_estate.Handshakes, Is.GreaterThan(handshakes));
        }

        [Test]
        public async Task AValidEntryReplacesTheRegionsOwnSetAndOverrides()
        {
            MakeSet();
            await m_archiver.SaveArchiveAsync(PathOf("set.oar"), true, null, false, CancellationToken.None);
            UUID[] other = { UUID.Random(), UUID.Random(), UUID.Random(), UUID.Random() };
            m_scene.TerrainMaterials.Replace(other, new List<GltfOverride>());

            Load("set.oar");

            Assert.That(m_scene.TerrainMaterials.Ids(), Is.EqualTo(Materials));
            Assert.That(m_scene.TerrainMaterials.Overrides(), Has.Count.EqualTo(2));
        }

        public static IEnumerable<TestCaseData> BadEntries()
        {
            UUID[] good = Materials;
            yield return new TestCaseData("an id that is not stored", EntryFor(new[] { good[0], good[1], good[2], UUID.Random() }, FourEmpty()));
            yield return new TestCaseData("a type that is not 57", EntryFor(new[] { good[0], good[1], good[2], Unrelated }, FourEmpty()));
            yield return new TestCaseData("a null id", EntryFor(new[] { good[0], good[1], good[2], UUID.Zero }, FourEmpty()));
            yield return new TestCaseData("three ids", EntryFor(new[] { good[0], good[1], good[2] }, FourEmpty()));
            yield return new TestCaseData("five ids", EntryFor(new[] { good[0], good[1], good[2], good[3], good[0] }, FourEmpty()));
            yield return new TestCaseData("three override maps", EntryFor(good, new OSDMap(), new OSDMap(), new OSDMap()));
            yield return new TestCaseData("a number that is not finite", EntryFor(good, new OSDMap { ["rf"] = OSD.FromReal(double.NaN) }, new OSDMap(), new OSDMap(), new OSDMap()));
            yield return new TestCaseData("a wrong type in an override", EntryFor(good, new OSDMap { ["mf"] = OSD.FromString("x") }, new OSDMap(), new OSDMap(), new OSDMap()));
            yield return new TestCaseData("not llsd", Text("this is not llsd"));
            yield return new TestCaseData("a document type", Text("<?xml version=\"1.0\"?><!DOCTYPE x [<!ENTITY a \"b\">]><llsd><map/></llsd>"));
            yield return new TestCaseData("an entry that is not a map", Text("<llsd><array/></llsd>"));
            yield return new TestCaseData("an oversized entry", Text("<llsd><string>" + new string('x', 70 * 1024) + "</string></llsd>"));
            yield return new TestCaseData("an entry of 5 MiB (the reader keeps 64 KiB and one byte of it)", Text("<llsd><string>" + new string('x', 5 * 1024 * 1024) + "</string></llsd>"));
        }

        [TestCaseSource(nameof(BadEntries))]
        public async Task ABadEntryClearsTheSetBecauseTheSettingsReplaceTheLegacyTexturesAndTheLoadGoesOn(string kind, byte[] entry)
        {
            // Owner decision of 2026-11-21 (review of brief 61 stage b): the archive's settings replace the region's legacy textures, so a set the region held would hide them from every viewer. A bad
            // entry is therefore treated as no entry: the set and its overrides are cleared and the viewers are told the archive's textures. The load itself does not fail.
            MakeSet();
            UUID texture = UUID.Random();
            m_scene.RegionInfo.RegionSettings.TerrainTexture1 = texture;
            await m_archiver.SaveArchiveAsync(PathOf("set.oar"), true, null, false, CancellationToken.None);
            WithTerrainEntries("set.oar", "bad.oar", entry);
            UUID[] mine = { UUID.Random(), UUID.Random(), UUID.Random(), UUID.Random() };
            m_scene.TerrainMaterials.Replace(mine, TwoOverrides());
            m_scene.RegionInfo.RegionSettings.TerrainTexture1 = UUID.Random();
            int handshakes = m_estate.Handshakes;

            ArchiveLoadResult result = Load("bad.oar");

            Assert.That(result.Failed, Is.False, kind + ": the load goes on");
            Assert.That(m_scene.TerrainMaterials.HasMaterials, Is.False, kind + ": the set is cleared");
            Assert.That(m_scene.TerrainMaterials.Overrides(), Is.Empty, kind + ": and the overrides");
            Assert.That(m_scene.RegionInfo.RegionSettings.TerrainTexture1, Is.EqualTo(texture), kind + ": the archive's legacy textures are what the region has");
            Assert.That(m_estate.Handshakes, Is.GreaterThan(handshakes), kind + ": every viewer is told");
        }

        [Test]
        public async Task ABadEntryInAMergeLoadLeavesTheSetAlone()
        {
            MakeSet();
            await m_archiver.SaveArchiveAsync(PathOf("set.oar"), true, null, false, CancellationToken.None);
            WithTerrainEntries("set.oar", "bad.oar", Text("this is not llsd"));
            UUID[] mine = { UUID.Random(), UUID.Random(), UUID.Random(), UUID.Random() };
            m_scene.TerrainMaterials.Replace(mine, new List<GltfOverride>());

            LoadMerge("bad.oar");

            Assert.That(m_scene.TerrainMaterials.Ids(), Is.EqualTo(mine), "a merge load leaves the settings, and so the set, alone");
        }

        [Test]
        public async Task ABadEntryInAnArchiveWithNoSettingsLeavesTheSetAlone()
        {
            MakeSet();
            await m_archiver.SaveArchiveAsync(PathOf("set.oar"), true, null, false, CancellationToken.None);
            using (Stream input = new GZipStream(File.OpenRead(PathOf("set.oar")), CompressionMode.Decompress))
            using (Stream output = new GZipStream(new FileStream(PathOf("nosettings-bad.oar"), FileMode.Create), CompressionMode.Compress))
            {
                TarArchiveReader reader = new TarArchiveReader(input);
                TarArchiveWriter writer = new TarArchiveWriter(output);
                byte[] data;
                while ((data = reader.ReadEntry(out string path, out TarArchiveReader.TarEntryType type)) != null)
                {
                    if (type == TarArchiveReader.TarEntryType.TYPE_NORMAL_FILE && !path.StartsWith(ArchiveConstants.SETTINGS_PATH, StringComparison.Ordinal) && !path.StartsWith(ArchiveConstants.TERRAIN_MATERIALS_PATH, StringComparison.Ordinal))
                        writer.WriteFile(path, data);
                }
                writer.WriteFile(ArchiveConstants.TERRAIN_MATERIALS_PATH + "bad.xml", Text("this is not llsd"));
                writer.Close();
            }
            UUID[] mine = { UUID.Random(), UUID.Random(), UUID.Random(), UUID.Random() };
            m_scene.TerrainMaterials.Replace(mine, new List<GltfOverride>());

            Load("nosettings-bad.oar");

            Assert.That(m_scene.TerrainMaterials.Ids(), Is.EqualTo(mine), "the settings were not replaced, so the legacy textures are not what the viewers need");
        }

        [Test]
        public async Task OnlyTheFirstOfTwoEntriesIsLoaded()
        {
            MakeSet();
            await m_archiver.SaveArchiveAsync(PathOf("set.oar"), true, null, false, CancellationToken.None);
            byte[] first = EntryFor(Materials, FourEmpty());
            byte[] second = EntryFor(new[] { Materials[3], Materials[2], Materials[1], Materials[0] }, FourEmpty());
            WithTerrainEntries("set.oar", "two.oar", first, second);
            m_scene.TerrainMaterials.Clear();

            Load("two.oar");

            Assert.That(m_scene.TerrainMaterials.Ids(), Is.EqualTo(Materials));
            Assert.That(m_scene.TerrainMaterials.Overrides(), Is.Empty, "the first entry's overrides, which hold none");
        }

        [Test]
        public async Task AMergeLoadLeavesTheTerrainMaterialsAlone()
        {
            MakeSet();
            await m_archiver.SaveArchiveAsync(PathOf("set.oar"), true, null, false, CancellationToken.None);
            UUID[] mine = { UUID.Random(), UUID.Random(), UUID.Random(), UUID.Random() };
            m_scene.TerrainMaterials.Replace(mine, new List<GltfOverride>());

            LoadMerge("set.oar");

            Assert.That(m_scene.TerrainMaterials.Ids(), Is.EqualTo(mine));
        }

        [Test]
        public async Task AMergeLoadOfAnArchiveWithNoEntryDoesNotClearTheSet()
        {
            StoreTheAssets();
            await m_archiver.SaveArchiveAsync(PathOf("none.oar"), true, null, false, CancellationToken.None);
            m_scene.TerrainMaterials.Replace((UUID[])Materials.Clone(), new List<GltfOverride>());

            LoadMerge("none.oar");

            Assert.That(m_scene.TerrainMaterials.HasMaterials, Is.True);
        }

        [Test]
        public async Task AnArchiveWithNoEntryLoadedOverRegionSettingsClearsTheSetAndTheOverrides()
        {
            StoreTheAssets();
            await m_archiver.SaveArchiveAsync(PathOf("none.oar"), true, null, false, CancellationToken.None);   // settings, no terrain materials
            m_scene.TerrainMaterials.Replace((UUID[])Materials.Clone(), TwoOverrides());

            Load("none.oar");

            Assert.That(m_scene.TerrainMaterials.HasMaterials, Is.False);
            Assert.That(m_scene.TerrainMaterials.Overrides(), Is.Empty);
        }

        [Test]
        public async Task AnArchiveWithNoSettingsAndNoEntryLeavesTheSetAlone()
        {
            StoreTheAssets();
            await m_archiver.SaveArchiveAsync(PathOf("none.oar"), true, null, false, CancellationToken.None);
            using (Stream input = new GZipStream(File.OpenRead(PathOf("none.oar")), CompressionMode.Decompress))
            using (Stream output = new GZipStream(new FileStream(PathOf("nosettings.oar"), FileMode.Create), CompressionMode.Compress))
            {
                TarArchiveReader reader = new TarArchiveReader(input);
                TarArchiveWriter writer = new TarArchiveWriter(output);
                byte[] data;
                while ((data = reader.ReadEntry(out string path, out TarArchiveReader.TarEntryType type)) != null)
                {
                    if (type == TarArchiveReader.TarEntryType.TYPE_NORMAL_FILE && !path.StartsWith(ArchiveConstants.SETTINGS_PATH, StringComparison.Ordinal))
                        writer.WriteFile(path, data);
                }
                writer.Close();
            }
            m_scene.TerrainMaterials.Replace((UUID[])Materials.Clone(), new List<GltfOverride>());

            Load("nosettings.oar");

            Assert.That(m_scene.TerrainMaterials.HasMaterials, Is.True, "the settings were not replaced, so the legacy textures are not what the viewers need");
        }

        [Test]
        public async Task AFilteredLoadHoldsTheMaterialsToTheWhitelist()
        {
            MakeSet();
            await m_archiver.SaveArchiveAsync(PathOf("set.oar"), true, null, false, CancellationToken.None);
            m_scene.TerrainMaterials.Clear();

            // A filtered load with a whitelist that names nobody who made these assets: the entry is left out (and the load goes on).
            ArchiveLoadResult result = Load("set.oar", new HashSet<UUID> { UUID.Random() });

            Assert.That(result.Failed, Is.False);
            Assert.That(m_scene.TerrainMaterials.HasMaterials, Is.False);
        }

        [Test]
        public async Task AnArchiveForARegionWhoseTableIsUnavailableLeavesTheEntryOutAndTheLoadGoesOn()
        {
            MakeSet();
            await m_archiver.SaveArchiveAsync(PathOf("set.oar"), true, null, false, CancellationToken.None);
            SceneHelper.TearDownScene(m_scene);
            RecordingDataStore store = new RecordingDataStore { TerrainMaterialsFailing = true };
            m_scene = SceneHelper.CreateFullScene(9270, 1000, 1000, UUID.Random(), "Terrain Archive Region", null, store);
            TerrainModule terrain = new TerrainModule();
            terrain.Initialize(m_config);
            terrain.AddRegion(m_scene);
            new SerializerModule().Initialize(m_scene, m_config);
            m_scene.RegisterModuleInterface<IEstateModule>(new CountingEstateModule());
            m_archiver = new ArchiverModule();
            m_archiver.Initialize(m_scene, m_config);

            ArchiveLoadResult result = Load("set.oar");

            Assert.That(result.Failed, Is.False);
            Assert.That(m_scene.TerrainMaterials.Available, Is.False);
        }
    }
}

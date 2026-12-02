using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.Configuration;
using Halcyon.Framework;
using Halcyon.Framework.Serialization;
using Halcyon.Region.CoreModules.World.Archiver;
using Halcyon.Region.CoreModules.World.LightShare;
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
    /// A region's extended environment in a region archive (handoff brief 16 session 2): a save writes it as <c>environment/&lt;region&gt;.xml</c>, a load puts it back (checked as any viewer's
    /// request is), an archive without it (every archive made before) loads as it always did and leaves the region's environment alone, and a bad one does not fail the load. Parcels are not in an
    /// archive at all (no land data), so a parcel's environment is not either.
    /// </summary>
    [TestFixture]
    public class ArchiveEnvironmentTests
    {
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
            public int RegionInfos;
            public void sendRegionInfoPacketToAll() { RegionInfos++; }
            public EstateResult EstateBanUser(UUID user, bool isBanned) { return EstateResult.Success; }
            public EstateResult EstateAllowUser(UUID user, bool isAllowed) { return EstateResult.Success; }
            public EstateResult EstateAllowGroup(UUID group, bool isAllowed) { return EstateResult.Success; }
            public EstateResult EstateQueryBannedUser(UUID user) { return EstateResult.Success; }
            public EstateResult EstateQueryAllowedUser(UUID user) { return EstateResult.Success; }
            public EstateResult EstateQueryAllowedGroup(UUID group) { return EstateResult.Success; }
        }

        private readonly IConfigSource m_config = CreateConfig();
        private QuietEstateModule m_estate;
        private Scene m_scene;
        private ArchiverModule m_archiver;
        private IExtEnvironment m_environment;
        private string m_dir;

        private static IConfigSource CreateConfig()
        {
            var config = new ConfigSource();
            config.AddConfig("Startup");
            return config;
        }

        [SetUp]
        public void SetUp()
        {
            m_dir = Path.Combine(Path.GetTempPath(), "halcyon-archiver-env-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(m_dir);
            m_scene = SceneHelper.CreateFullScene(9267, 1000, 1000);
            TerrainModule terrain = new TerrainModule();
            terrain.Initialize(m_config);
            terrain.AddRegion(m_scene);
            new SerializerModule().Initialize(m_scene, m_config);
            m_estate = new QuietEstateModule();
            m_scene.RegisterModuleInterface<IEstateModule>(m_estate);
            ExtEnvironmentModule environment = new ExtEnvironmentModule();
            environment.Initialize(m_config);
            environment.AddRegion(m_scene);
            m_environment = environment;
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

        private static string Body(string name, int length = 21600)
        {
            OSDMap day = DefaultEnvironments.DefaultDayCycle();
            day["name"] = OSD.FromString(name);
            return OSDParser.SerializeLLSDXmlString(new OSDMap
            {
                ["environment"] = new OSDMap { ["day_cycle"] = day, ["day_length"] = OSD.FromInteger(length), ["day_offset"] = OSD.FromInteger(3600),
                    ["track_altitudes"] = new OSDArray { OSD.FromReal(500), OSD.FromReal(1500), OSD.FromReal(2500) } },
            });
        }

        private OSDMap Current() { return (OSDMap)((OSDMap)OSDParser.DeserializeLLSDXml(m_environment.ExportRegionEnvironment()))["environment"]; }

        private void Load(string name)
        {
            m_archiver.LoadArchive(PathOf(name), false, false, null, CancellationToken.None, () => true, null, ArchiveLimits.Default);
        }

        /// <summary>The archive's entry names (a tar inside gzip).</summary>
        private string[] Entries(string name)
        {
            using (Stream stream = new GZipStream(File.OpenRead(PathOf(name)), CompressionMode.Decompress))
            {
                TarArchiveReader tar = new TarArchiveReader(stream);
                System.Collections.Generic.List<string> names = new System.Collections.Generic.List<string>();
                while (tar.ReadEntry(out string path, out TarArchiveReader.TarEntryType type) != null)
                    names.Add(path);
                return names.ToArray();
            }
        }

        [Test]
        public async Task ASaveWritesTheRegionsEnvironmentAndALoadPutsItBack()
        {
            Assert.That(m_environment.ImportRegionEnvironment(Body("Saved day")), Is.True);
            await m_archiver.SaveArchiveAsync(PathOf("region.oar"), false, null, false, CancellationToken.None);
            Assert.That(Entries("region.oar").Any(e => e.StartsWith("environment/") && e.EndsWith(".xml")), Is.True, "an entry of its own, beside settings/ and terrains/");

            Assert.That(m_environment.ImportRegionEnvironment(Body("Another day", 28800)), Is.True);
            Assert.That(Current()["day_length"].AsInteger(), Is.EqualTo(28800));

            Load("region.oar");

            OSDMap back = Current();
            Assert.That(((OSDMap)back["day_cycle"])["name"].AsString(), Is.EqualTo("Saved day"));
            Assert.That(back["day_length"].AsInteger(), Is.EqualTo(21600));
            Assert.That(back["day_offset"].AsInteger(), Is.EqualTo(3600));
            Assert.That(((OSDArray)back["track_altitudes"]).Select(a => a.AsReal()), Is.EqualTo(new[] { 500.0, 1500.0, 2500.0 }));
        }

        [Test]
        public async Task AnArchiveWithoutAnEnvironmentLoadsAsItAlwaysDidAndLeavesTheRegionsEnvironmentAlone()
        {
            // An archive as every earlier build wrote it: the same save, with the environment entry taken out.
            await m_archiver.SaveArchiveAsync(PathOf("new.oar"), false, null, false, CancellationToken.None);
            using (Stream input = new GZipStream(File.OpenRead(PathOf("new.oar")), CompressionMode.Decompress))
            using (Stream output = new GZipStream(new FileStream(PathOf("old.oar"), FileMode.Create), CompressionMode.Compress))
            {
                TarArchiveReader reader = new TarArchiveReader(input);
                TarArchiveWriter writer = new TarArchiveWriter(output);
                byte[] data;
                while ((data = reader.ReadEntry(out string path, out TarArchiveReader.TarEntryType type)) != null)
                {
                    if (!path.StartsWith("environment/") && type == TarArchiveReader.TarEntryType.TYPE_NORMAL_FILE)
                        writer.WriteFile(path, data);
                }
                writer.Close();
            }
            Assert.That(Entries("old.oar").Any(e => e.StartsWith("environment/")), Is.False);
            Assert.That(m_environment.ImportRegionEnvironment(Body("Mine")), Is.True);

            ArchiveLoadResult result = m_archiver.LoadArchive(PathOf("old.oar"), false, false, null, CancellationToken.None, () => true, null, ArchiveLimits.Default);

            Assert.That(result.Failed, Is.False);
            Assert.That(((OSDMap)Current()["day_cycle"])["name"].AsString(), Is.EqualTo("Mine"), "the region keeps the environment it had");
        }

        [Test]
        public async Task AnEnvironmentThatIsNotValidDoesNotFailTheLoadAndTheRegionKeepsItsOwn()
        {
            await m_archiver.SaveArchiveAsync(PathOf("new.oar"), false, null, false, CancellationToken.None);
            using (Stream input = new GZipStream(File.OpenRead(PathOf("new.oar")), CompressionMode.Decompress))
            using (Stream output = new GZipStream(new FileStream(PathOf("bad.oar"), FileMode.Create), CompressionMode.Compress))
            {
                TarArchiveReader reader = new TarArchiveReader(input);
                TarArchiveWriter writer = new TarArchiveWriter(output);
                byte[] data;
                while ((data = reader.ReadEntry(out string path, out TarArchiveReader.TarEntryType type)) != null)
                {
                    if (type != TarArchiveReader.TarEntryType.TYPE_NORMAL_FILE)
                        continue;
                    writer.WriteFile(path, path.StartsWith("environment/") ? System.Text.Encoding.UTF8.GetBytes("<llsd><map><key>environment</key><map><key>day_cycle</key><string>nonsense</string></map></map></llsd>") : data);
                }
                writer.Close();
            }
            Assert.That(m_environment.ImportRegionEnvironment(Body("Mine")), Is.True);

            ArchiveLoadResult result = m_archiver.LoadArchive(PathOf("bad.oar"), false, false, null, CancellationToken.None, () => true, null, ArchiveLimits.Default);

            Assert.That(result.Failed, Is.False, "the objects and terrain are what the load is for");
            Assert.That(((OSDMap)Current()["day_cycle"])["name"].AsString(), Is.EqualTo("Mine"));
        }

        [Test]
        public void AnImportedEnvironmentIsCheckedAsAnyRequestIsAndARefusedOneChangesNothing()
        {
            Assert.That(m_environment.ImportRegionEnvironment(Body("Good")), Is.True);
            int version = Current()["env_version"].AsInteger();

            Assert.That(m_environment.ImportRegionEnvironment("not llsd"), Is.False);
            Assert.That(m_environment.ImportRegionEnvironment(Body("Too short a day", 60)), Is.False, "a day shorter than four hours");

            Assert.That(Current()["env_version"].AsInteger(), Is.EqualTo(version));
            Assert.That(((OSDMap)Current()["day_cycle"])["name"].AsString(), Is.EqualTo("Good"));
        }

        /// <summary>A copy of an archive with its environment entries replaced by <paramref name="environments"/> (in that order, written after everything else); the other entries as they were.</summary>
        private void WithEnvironments(string from, string to, params byte[][] environments)
        {
            using (Stream input = new GZipStream(File.OpenRead(PathOf(from)), CompressionMode.Decompress))
            using (Stream output = new GZipStream(new FileStream(PathOf(to), FileMode.Create), CompressionMode.Compress))
            {
                TarArchiveReader reader = new TarArchiveReader(input);
                TarArchiveWriter writer = new TarArchiveWriter(output);
                byte[] data;
                while ((data = reader.ReadEntry(out string path, out TarArchiveReader.TarEntryType type)) != null)
                {
                    if (!path.StartsWith("environment/") && type == TarArchiveReader.TarEntryType.TYPE_NORMAL_FILE)
                        writer.WriteFile(path, data);
                }
                for (int i = 0; i < environments.Length; i++)
                    writer.WriteFile("environment/entry" + i + ".xml", environments[i]);
                writer.Close();
            }
        }

        private static byte[] Utf8(string text) { return System.Text.Encoding.UTF8.GetBytes(text); }

        [Test]
        public async Task AnEnvironmentEntryThatStartsWithAByteOrderMarkIsLoaded()
        {
            await m_archiver.SaveArchiveAsync(PathOf("new.oar"), false, null, false, CancellationToken.None);
            byte[] withBom = new byte[] { 0xEF, 0xBB, 0xBF }.Concat(Utf8(Body("From an editor"))).ToArray();
            WithEnvironments("new.oar", "bom.oar", withBom);

            Load("bom.oar");

            Assert.That(((OSDMap)Current()["day_cycle"])["name"].AsString(), Is.EqualTo("From an editor"), "a BOM is not part of the document");
        }

        [Test]
        public async Task OnlyTheFirstOfSeveralEnvironmentEntriesIsAppliedAndTheRegionIsToldOnce()
        {
            await m_archiver.SaveArchiveAsync(PathOf("new.oar"), false, null, false, CancellationToken.None);
            WithEnvironments("new.oar", "many.oar", Utf8(Body("First")), Utf8(Body("Second")), Utf8(Body("Third")));
            int before = m_estate.RegionInfos;

            Load("many.oar");

            Assert.That(((OSDMap)Current()["day_cycle"])["name"].AsString(), Is.EqualTo("First"), "not the last");
            Assert.That(m_estate.RegionInfos - before, Is.EqualTo(1), "one broadcast, not one for each entry");
        }

        [Test]
        public async Task AnEntryThatIsTheDefaultEnvironmentIsNotStoredAsAnExplicitOneInARegionThatHasNone()
        {
            await m_archiver.SaveArchiveAsync(PathOf("default.oar"), false, null, false, CancellationToken.None);
            Assert.That(Current()["is_default"].AsBoolean(), Is.True);
            int version = Current()["env_version"].AsInteger();
            int before = m_estate.RegionInfos;

            Load("default.oar");

            Assert.That(Current()["is_default"].AsBoolean(), Is.True, "still no day cycle of its own");
            Assert.That(Current()["env_version"].AsInteger(), Is.EqualTo(version), "nothing was stored");
            Assert.That(m_estate.RegionInfos, Is.EqualTo(before), "and nobody was told of a change that is none");
        }

        [Test]
        public async Task AnEntryThatIsTheDefaultEnvironmentResetsARegionThatHadItsOwn()
        {
            await m_archiver.SaveArchiveAsync(PathOf("default.oar"), false, null, false, CancellationToken.None);
            Assert.That(m_environment.ImportRegionEnvironment(Body("Mine", 28800)), Is.True);

            Load("default.oar");

            OSDMap back = Current();
            Assert.That(back["is_default"].AsBoolean(), Is.True, "the archive's region had the default");
            Assert.That(back["day_length"].AsInteger(), Is.EqualTo(14400));
        }

        [Test]
        public async Task AnEntryWithTheDefaultDayButItsOwnDayLengthKeepsTheLengthAndStoresNoDayCycle()
        {
            await m_archiver.SaveArchiveAsync(PathOf("default.oar"), false, null, false, CancellationToken.None);
            OSDMap env = Current();
            env["day_length"] = OSD.FromInteger(30000);   // what a region with only its length set exports: is_default is still true
            WithEnvironments("default.oar", "length.oar", Utf8(OSDParser.SerializeLLSDXmlString(new OSDMap { ["environment"] = env })));

            Load("length.oar");

            OSDMap back = Current();
            Assert.That(back["day_length"].AsInteger(), Is.EqualTo(30000));
            Assert.That(back["is_default"].AsBoolean(), Is.True, "the default day was not made explicit");
        }

        [Test]
        public void ASettingsAssetInAnObjectHasAFileExtensionInAnArchive()
        {
            Assert.That(ArchiveConstants.ASSET_TYPE_TO_EXTENSION.ContainsKey((sbyte)AssetType.Settings), Is.True, "or it cannot be written, and an archive of an object holding settings could not be saved whole");
            string extension = ArchiveConstants.ASSET_TYPE_TO_EXTENSION[(sbyte)AssetType.Settings];
            Assert.That(ArchiveConstants.EXTENSION_TO_ASSET_TYPE[extension], Is.EqualTo((sbyte)AssetType.Settings), "and read back by it");
        }
    }
}

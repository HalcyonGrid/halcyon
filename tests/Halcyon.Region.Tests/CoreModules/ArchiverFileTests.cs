using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.Configuration;
using Halcyon.Framework;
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
    /// The archiver's file operations as the admin API's content routes use them (ADR 0037 decision 8, brief 43 stage 3): a save is written to a temporary file and renamed when it is complete (a failed
    /// or cancelled save leaves nothing under the name), a load touches nothing of the region until the whole archive has been read (so a cancelled or failed load leaves the region as it was), and a
    /// scan or an inspection changes nothing.
    /// </summary>
    [TestFixture]
    public class ArchiverFileTests
    {
        // Region settings are applied by a load and the region then tells its viewers (the estate module does); the scene of these tests has none.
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
        private TerrainModule m_terrain;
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
            m_dir = Path.Combine(Path.GetTempPath(), "halcyon-archiver-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(m_dir);
            m_scene = SceneHelper.CreateFullScene(9000, 1000, 1000);
            m_terrain = new TerrainModule();
            m_terrain.Initialize(m_config);
            m_terrain.AddRegion(m_scene);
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

        private string PathOf(string name)
        {
            return Path.Combine(m_dir, name);
        }

        private SceneObjectPart AddPart(string name, UUID owner, UUID creator = default)
        {
            var part = new SceneObjectPart(owner, PrimitiveBaseShape.CreateSphere(), new Vector3(10, 20, 30), Quaternion.Identity, Vector3.Zero, false) { Name = name };
            if (creator != UUID.Zero)
                part.CreatorID = creator;
            m_scene.AddNewSceneObject(new SceneObjectGroup(part), false);
            return part;
        }

        private IEnumerable<string> Leftovers()
        {
            return Directory.EnumerateFiles(m_dir, AtomicFile.TemporaryPrefix + "*");
        }

        [Test]
        public async Task ASaveIsWrittenThroughATemporaryFileAndRenamedWhenComplete()
        {
            AddPart("one", UUID.Random());
            AddPart("two", UUID.Random());
            List<bool> fileWasThereWhenAnnounced = new List<bool>();
            m_scene.EventManager.OnOarFileSaved += (id, message) => fileWasThereWhenAnnounced.Add(File.Exists(PathOf("region.oar")));

            ArchiveSaveResult result = await m_archiver.SaveArchiveAsync(PathOf("region.oar"), false, null, false, CancellationToken.None);

            Assert.That(result.Objects, Is.EqualTo(2));
            Assert.That(File.Exists(PathOf("region.oar")), Is.True);
            Assert.That(new FileInfo(PathOf("region.oar")).Length, Is.GreaterThan(0));
            Assert.That(Leftovers(), Is.Empty, "no temporary file is left");
            Assert.That(fileWasThereWhenAnnounced, Is.EqualTo(new[] { true }), "the saved event fires once, after the file is in place");
        }

        [Test]
        public async Task ASaveWithoutOverwriteNeverReplacesAnExistingFileAndLeavesNothingBehind()
        {
            AddPart("one", UUID.Random());
            File.WriteAllText(PathOf("taken.oar"), "the first file");

            await Assert.ThrowsAsync<IOException>(async () => await m_archiver.SaveArchiveAsync(PathOf("taken.oar"), false, null, false, CancellationToken.None));

            Assert.That(File.ReadAllText(PathOf("taken.oar")), Is.EqualTo("the first file"), "the first file is as it was");
            Assert.That(Leftovers(), Is.Empty);

            ArchiveSaveResult replaced = await m_archiver.SaveArchiveAsync(PathOf("taken.oar"), false, null, true, CancellationToken.None);
            Assert.That(replaced.Objects, Is.EqualTo(1));
            Assert.That(new FileInfo(PathOf("taken.oar")).Length, Is.GreaterThan("the first file".Length), "overwrite replaces the file whole");
            Assert.That(Leftovers(), Is.Empty);
        }

        [Test]
        public async Task ACancelledSaveLeavesNothingUnderItsName()
        {
            AddPart("one", UUID.Random());
            using CancellationTokenSource cancel = new CancellationTokenSource();
            cancel.Cancel();

            await Assert.CatchAsync<OperationCanceledException>(async () => await m_archiver.SaveArchiveAsync(PathOf("never.oar"), false, null, false, cancel.Token));

            Assert.That(File.Exists(PathOf("never.oar")), Is.False);
            Assert.That(Directory.EnumerateFileSystemEntries(m_dir), Is.Empty, "not even a temporary file");
        }

        [Test]
        public async Task ASaveThatFailsLeavesNothingUnderItsName()
        {
            AddPart("one", UUID.Random());

            await Assert.ThrowsAsync<DirectoryNotFoundException>(async () => await m_archiver.SaveArchiveAsync(PathOf(Path.Combine("missing", "x.oar")), false, null, false, CancellationToken.None));

            Assert.That(Directory.EnumerateFileSystemEntries(m_dir), Is.Empty);
        }

        [Test]
        public void TheConsolesPathSaveIsAtomicToo()
        {
            AddPart("one", UUID.Random());
            ManualResetEventSlim done = new ManualResetEventSlim(false);
            m_scene.EventManager.OnOarFileSaved += (id, message) => done.Set();
            File.WriteAllText(PathOf("console.oar"), "older");

            m_archiver.ArchiveRegion(PathOf("console.oar"), false);

            Assert.That(done.Wait(20000), Is.True);
            Assert.That(new FileInfo(PathOf("console.oar")).Length, Is.GreaterThan("older".Length), "the console's save replaces the file, as it always did, whole");
            Assert.That(Leftovers(), Is.Empty);
        }

        [Test]
        public async Task ALoadPutsTheObjectsAndTheTerrainBackAndSaysHowMany()
        {
            AddPart("one", UUID.Random());
            AddPart("two", UUID.Random());
            m_scene.Heightmap[10, 10] = 31.5;
            await m_archiver.SaveArchiveAsync(PathOf("region.oar"), false, null, false, CancellationToken.None);

            // Change the region so that finding the archive's content afterwards proves the load put it there.
            m_scene.Heightmap[10, 10] = 5.0;
            AddPart("extra", UUID.Random());
            Assert.That(m_scene.CountAllObjects(), Is.EqualTo(3));
            List<(int, int)> progress = new List<(int, int)>();

            ArchiveLoadResult result = m_archiver.LoadArchive(PathOf("region.oar"), false, false, null, CancellationToken.None, () => true, (done, total) => progress.Add((done, total)), ArchiveLimits.Default);

            Assert.That((result.ObjectsInArchive, result.ObjectsLoaded, result.Failed), Is.EqualTo((2, 2, false)));
            Assert.That(m_scene.CountAllObjects(), Is.EqualTo(2), "the load replaced the region's objects");
            Assert.That(m_scene.GetSceneObjectPart("extra"), Is.Null);
            Assert.That(m_scene.Heightmap[10, 10], Is.EqualTo(31.5).Within(0.01), "and its terrain");
            Assert.That(progress.Last(), Is.EqualTo((2, 2)));
            Assert.That(progress.Select(p => p.Item1), Is.Ordered);
        }

        [Test]
        public async Task ALoadCancelledBeforeItsPointOfNoReturnLeavesTheRegionAsItWas()
        {
            AddPart("one", UUID.Random());
            m_scene.Heightmap[10, 10] = 31.5;
            await m_archiver.SaveArchiveAsync(PathOf("region.oar"), false, null, false, CancellationToken.None);
            m_scene.Heightmap[10, 10] = 5.0;
            AddPart("keep me", UUID.Random());

            using CancellationTokenSource cancel = new CancellationTokenSource();
            cancel.Cancel();
            Assert.Throws<OperationCanceledException>(() => m_archiver.LoadArchive(PathOf("region.oar"), false, false, null, cancel.Token, () => true, null, ArchiveLimits.Default));
            Assert.Throws<OperationCanceledException>(() => m_archiver.LoadArchive(PathOf("region.oar"), false, false, null, CancellationToken.None, () => false, null, ArchiveLimits.Default),
                "the point of no return said no (a job that was cancelled)");

            Assert.That(m_scene.GetSceneObjectPart("keep me"), Is.Not.Null, "the region's objects are untouched");
            Assert.That(m_scene.CountAllObjects(), Is.EqualTo(2));
            Assert.That(m_scene.Heightmap[10, 10], Is.EqualTo(5.0).Within(0.01), "and so is its terrain: it is applied after the point of no return, with the objects");
        }

        [Test]
        public void AnArchiveThatCannotBeReadFailsTheLoadAndLeavesTheRegionAsItWas()
        {
            AddPart("keep me", UUID.Random());
            File.WriteAllText(PathOf("garbage.oar"), "this is not a gzip file at all, and certainly not a tar");

            Assert.Throws<ArchiveLoadFailedException>(() => m_archiver.LoadArchive(PathOf("garbage.oar"), false, false, null, CancellationToken.None, () => true, null, ArchiveLimits.Default));

            Assert.That(m_scene.GetSceneObjectPart("keep me"), Is.Not.Null);
        }

        [Test]
        public async Task AnInspectionCountsWhatTheArchiveHoldsAndChangesNothing()
        {
            AddPart("one", UUID.Random());
            AddPart("two", UUID.Random());
            AddPart("three", UUID.Random());
            await m_archiver.SaveArchiveAsync(PathOf("region.oar"), false, null, false, CancellationToken.None);
            AddPart("added later", UUID.Random());

            ArchiveContents contents = m_archiver.InspectArchive(PathOf("region.oar"), CancellationToken.None, ArchiveLimits.Default);

            Assert.That((contents.Objects, contents.Assets, contents.HasTerrain, contents.HasSettings), Is.EqualTo((3, 0, true, true)));
            Assert.That(m_scene.CountAllObjects(), Is.EqualTo(4));

            File.WriteAllText(PathOf("garbage.oar"), "not an archive");
            Assert.Throws<ArchiveReadFailedException>(() => m_archiver.InspectArchive(PathOf("garbage.oar"), CancellationToken.None, ArchiveLimits.Default));
        }

        [Test]
        public async Task AScanNamesTheCreatorsOfTheAssetsTheObjectsUseAndChangesNothing()
        {
            UUID creator = UUID.Random();
            SceneObjectPart part = AddPart("mesh", UUID.Random(), creator);
            part.Shape.SculptType = (byte)SculptType.Mesh;
            part.Shape.SculptTexture = UUID.Random();
            await m_archiver.SaveArchiveAsync(PathOf("region.oar"), false, null, false, CancellationToken.None);
            int before = m_scene.CountAllObjects();

            ArchiveScanResult scan = m_archiver.ScanArchive(PathOf("region.oar"), CancellationToken.None, ArchiveLimits.Default);

            Assert.That(scan.Creators.Select(c => (c.Id, c.Assets)), Is.EqualTo(new[] { (creator.Guid, 1) }));
            Assert.That(scan.Objects, Is.EqualTo(1));
            Assert.That(m_scene.CountAllObjects(), Is.EqualTo(before));
        }

        // ---- review F4: bounds on what an archive may make the process read, and no DTD in its XML ----

        private const string EntityBomb = "<?xml version=\"1.0\"?><!DOCTYPE lolz [<!ENTITY lol \"lol\"><!ENTITY lol2 \"&lol;&lol;&lol;&lol;&lol;&lol;&lol;&lol;&lol;&lol;\">]><SceneObjectGroup>&lol2;</SceneObjectGroup>";

        [Test]
        public void AnObjectDocumentWithADoctypeIsRefusedAndNoEntityIsExpanded()
        {
            Assert.Throws<System.Xml.XmlException>(() => Halcyon.Region.Framework.Scenes.Serialization.SceneXmlLoader.DeserializeGroupFromXml2(EntityBomb));
            Assert.Throws<System.Xml.XmlException>(() => Halcyon.Framework.Serialization.External.RegionSettingsSerializer.Deserialize(EntityBomb.Replace("SceneObjectGroup", "RegionSettings")));
        }

        private string TwoEntryArchive()
        {
            string path = PathOf("two.tar.gz");
            using (Stream stream = new System.IO.Compression.GZipStream(new FileStream(path, FileMode.Create), System.IO.Compression.CompressionMode.Compress))
            {
                Halcyon.Framework.Serialization.TarArchiveWriter tar = new Halcyon.Framework.Serialization.TarArchiveWriter(stream);
                tar.WriteFile("objects/a.xml", new byte[3000]);
                tar.WriteFile("objects/b.xml", new byte[3000]);
                tar.Close();
            }
            return path;
        }

        [Test]
        public void AnEntryOverTheLimitAndAnArchiveWhoseEntriesAddUpOverTheLimitAreRefusedWhileReading()
        {
            string path = TwoEntryArchive();

            Assert.Throws<ArchiveTooLargeException>(() => m_archiver.InspectArchive(path, CancellationToken.None, new ArchiveLimits(1_000_000, 2000)), "an entry of 3000 bytes against a limit of 2000");
            Assert.Throws<ArchiveTooLargeException>(() => m_archiver.InspectArchive(path, CancellationToken.None, new ArchiveLimits(5000, 4000)), "6000 bytes in all against a limit of 5000");
            Assert.That(m_archiver.InspectArchive(path, CancellationToken.None, new ArchiveLimits(10_000, 4000)).Objects, Is.EqualTo(2));
            Assert.Throws<ArchiveTooLargeException>(() => m_archiver.InspectArchive(path, CancellationToken.None, new ArchiveLimits(100, 100)), "the file itself is over the limit");
        }

        [Test]
        public async Task ALoadPutsTheTerrainOfTheArchiveIntoPhysicsBeforeItsObjectsGoIn()
        {
            // The terrain the archive carries is far above the one the region has. Physical objects that go in with it must find the new ground under them: the physics terrain is replaced when the
            // load applies the terrain, not at the scene's next terrain tick (a second or more later, by when a physical box that fell on the old ground has fallen through the new one and is returned).
            for (int x = 0; x < 256; x++)
                for (int y = 0; y < 256; y++)
                    m_scene.Heightmap[x, y] = 60.0;
            AddPart("one", UUID.Random());
            await m_archiver.SaveArchiveAsync(PathOf("region.oar"), false, null, false, CancellationToken.None);

            m_archiver.LoadArchive(PathOf("region.oar"), false, false, null, CancellationToken.None, () => true, null, ArchiveLimits.Default);

            // The ray cast goes through the physics thread's queue, behind the terrain command the load queued.
            var hits = m_scene.PhysicsScene.RayCastWorld(new Vector3(100f, 100f, 200f), new Vector3(0f, 0f, -1f), 300f, 1);
            Assert.That(hits, Has.Count.EqualTo(1));
            Assert.That(hits[0].Position.Z, Is.EqualTo(60f).Within(0.5f), "the physics terrain is the archive's");
        }

        [Test]
        public async Task ACancelThatArrivesWhenTheFileIsAlreadyInPlaceChangesNothingAndTheSaveReportsSuccess()
        {
            AddPart("one", UUID.Random());
            using CancellationTokenSource cancel = new CancellationTokenSource();
            // The "saved" event fires once the file is in place: cancelling from it is a cancel at the last instant.
            m_scene.EventManager.OnOarFileSaved += (id, message) => cancel.Cancel();

            ArchiveSaveResult result = await m_archiver.SaveArchiveAsync(PathOf("last.oar"), false, null, false, cancel.Token);

            Assert.That(result.Objects, Is.EqualTo(1), "the save is reported as what it was: finished");
            Assert.That(File.Exists(PathOf("last.oar")), Is.True);
            Assert.That(Leftovers(), Is.Empty);
        }

        /// <summary>
        /// Issue #74 (a save reported done while the file was still growing) with assets, whose requests are asynchronous: when the save says it is done the file holds every object and
        /// every asset, and it is not touched again. Issue #111: a mesh asset goes in and comes back byte for byte, as a mesh.
        /// </summary>
        [Test]
        public async Task ASaveWithAssetsIsCompleteWhenItReportsDoneAndAMeshSurvivesTheRoundTripByteForByte()
        {
            byte[] meshBytes = new byte[40000];
            new Random(74).NextBytes(meshBytes);
            UUID mesh = UUID.Random();
            m_scene.CommsManager.AssetCache.AddAsset(new AssetBase(mesh, "a mesh") { Type = (sbyte)AssetType.Mesh, Data = meshBytes }, AssetRequestInfo.InternalRequest());
            for (int i = 0; i < 40; i++)
            {
                SceneObjectPart part = AddPart("mesh " + i, UUID.Random());
                part.Shape.SculptEntry = true;
                part.Shape.SculptType = (byte)SculptType.Mesh;
                part.Shape.SculptTexture = mesh;
            }

            ArchiveSaveResult result = await m_archiver.SaveArchiveAsync(PathOf("meshes.oar"), true, null, false, CancellationToken.None);
            long sizeWhenDone = new FileInfo(PathOf("meshes.oar")).Length;

            Assert.That((result.Objects, result.AssetsFound), Is.EqualTo((40, 1)), "the one asset the store has (the other is the default texture, which no store holds)");
            int objects = 0;
            byte[] meshInArchive = null;
            using (FileStream file = File.OpenRead(PathOf("meshes.oar")))
            using (System.IO.Compression.GZipStream unzipped = new System.IO.Compression.GZipStream(file, System.IO.Compression.CompressionMode.Decompress))
            {
                Halcyon.Framework.Serialization.TarArchiveReader reader = new Halcyon.Framework.Serialization.TarArchiveReader(unzipped);
                byte[] data;
                while ((data = reader.ReadEntry(out string path, out Halcyon.Framework.Serialization.TarArchiveReader.TarEntryType type)) != null)
                {
                    if (type != Halcyon.Framework.Serialization.TarArchiveReader.TarEntryType.TYPE_NORMAL_FILE)
                        continue;
                    if (path.StartsWith(Halcyon.Framework.Serialization.ArchiveConstants.OBJECTS_PATH, StringComparison.Ordinal))
                        objects++;
                    if (path == Halcyon.Framework.Serialization.ArchiveConstants.ASSETS_PATH + mesh + "_mesh.llmesh")
                        meshInArchive = data;
                }
            }
            Assert.That(objects, Is.EqualTo(40), "every object is in the file");
            Assert.That(meshInArchive, Is.EqualTo(meshBytes), "the mesh, byte for byte, under the name that says it is a mesh");

            await System.Threading.Tasks.Task.Delay(500);
            Assert.That(new FileInfo(PathOf("meshes.oar")).Length, Is.EqualTo(sizeWhenDone), "the file is not written to after the save said it was done");

            // and it loads: the objects are put back and the mesh is in the store as a mesh with the same bytes
            ArchiveLoadResult loaded = m_archiver.LoadArchive(PathOf("meshes.oar"), false, false, null, CancellationToken.None, () => true, null, ArchiveLimits.Default);
            Assert.That((loaded.ObjectsLoaded, loaded.AssetsFailed, loaded.Failed), Is.EqualTo((40, 0, false)));
            AssetBase stored = m_scene.CommsManager.AssetCache.GetAsset(mesh, AssetRequestInfo.InternalRequest());
            Assert.That(stored.Type, Is.EqualTo((sbyte)AssetType.Mesh));
            Assert.That(stored.Data, Is.EqualTo(meshBytes));
            Assert.That(m_scene.GetSceneObjectPart("mesh 7").Shape.SculptTexture, Is.EqualTo(mesh));
        }
    }
}

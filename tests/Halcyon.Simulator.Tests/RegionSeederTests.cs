using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.ApplicationPlugins.SeedRegion;
using Halcyon.Configuration;
using Halcyon.Framework;
using Halcyon.Region.CoreModules.World.Archiver;
using Halcyon.Region.CoreModules.World.Estate;
using Halcyon.Region.CoreModules.World.Serializer;
using Halcyon.Region.CoreModules.World.Terrain;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Simulator.Tests
{
    /// <summary>
    /// <c>[Startup] seed_oar</c> (handoff brief 32): a region loads an archive into an empty region once, and never over content. "Empty" is no objects and the terrain a new region is
    /// given; "once" is the marker <c>seed/&lt;region UUID&gt;.done</c> under the data directory, written only after the objects and the terrain are in the region's store.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public sealed class RegionSeederTests
    {
        // A load applies region settings and then tells the viewers; the scene of these tests has no estate module.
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

        private string m_dir;
        private string m_dataDir;
        private string m_oar;
        private Scene m_source;
        private ArchiverModule m_sourceArchiver;
        private RecordingDataStore m_store;
        private Scene m_target;
        private ArchiverModule m_targetArchiver;
        private TerrainModule m_targetTerrain;
        private readonly UUID m_regionId = UUID.Random();
        private readonly UUID m_owner = UUID.Random();

        private static ushort FreePort()
        {
            TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            try
            {
                return (ushort)((IPEndPoint)listener.LocalEndpoint).Port;
            }
            finally
            {
                listener.Stop();
            }
        }

        private static Scene NewScene(UUID regionId, RecordingDataStore store, out TerrainModule terrain, out ArchiverModule archiver)
        {
            ConfigSource config = new ConfigSource();
            config.AddConfig("Startup");
            Scene scene = SceneHelper.CreateFullScene(FreePort(), 1000, 1000, regionId, "Seeded", null, store);
            terrain = new TerrainModule();
            terrain.Initialize(config);
            terrain.AddRegion(scene);
            new SerializerModule().Initialize(scene, config);
            scene.RegisterModuleInterface<IEstateModule>(new QuietEstateModule());
            archiver = new ArchiverModule();
            archiver.Initialize(scene, config);
            return scene;
        }

        private static SceneObjectPart AddPart(Scene scene, string name, UUID owner)
        {
            SceneObjectPart part = new SceneObjectPart(owner, PrimitiveBaseShape.CreateSphere(), new Vector3(10, 20, 30), Quaternion.Identity, Vector3.Zero, false) { Name = name };
            scene.AddNewSceneObject(new SceneObjectGroup(part), false);
            return part;
        }

        [SetUp]
        public void SetUp()
        {
            m_dir = Path.Combine(Path.GetTempPath(), "halcyon-seed-" + Guid.NewGuid().ToString("N"));
            m_dataDir = Path.Combine(m_dir, "data");
            Directory.CreateDirectory(m_dataDir);
            m_oar = Path.Combine(m_dir, "world.oar");

            // The world: four objects, one of them no-copy, and a terrain that is not the default one.
            m_source = NewScene(UUID.Random(), null, out TerrainModule sourceTerrain, out m_sourceArchiver);
            UUID owner = m_owner;
            AddPart(m_source, "one", owner);
            AddPart(m_source, "two", owner);
            AddPart(m_source, "three", owner);
            // An object that cannot be copied: the world has one (the no-copy cube), and a load that is not told to reassign owners leaves such objects out.
            SceneObjectPart noCopy = AddPart(m_source, "no-copy", owner);
            noCopy.BaseMask &= ~(uint)PermissionMask.Copy;
            noCopy.OwnerMask &= ~(uint)PermissionMask.Copy;
            noCopy.NextOwnerMask &= ~(uint)PermissionMask.Copy;
            for (int x = 0; x < 256; x++)
                for (int y = 0; y < 256; y++)
                    m_source.Heightmap[x, y] = 25.0 + (x / 256.0);
            m_sourceArchiver.SaveArchiveAsync(m_oar, false, null, false, CancellationToken.None).GetAwaiter().GetResult();

            m_store = new RecordingDataStore();
            m_target = NewScene(m_regionId, m_store, out m_targetTerrain, out m_targetArchiver);
            // The account that owns the world is one the grid knows (the test account of the Compose grid), so reassignment leaves the objects as they are.
            ((TestCommunicationsManager)m_target.CommsManager).Profiles.Set(m_owner, 0);
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(m_target);
            SceneHelper.TearDownScene(m_source);
            if (Directory.Exists(m_dir))
                Directory.Delete(m_dir, true);
        }

        private string Marker
        {
            get { return Path.Combine(m_dataDir, "seed", m_regionId.ToString() + ".done"); }
        }

        private static IConfigSource ConfigWith(string seedOar)
        {
            ConfigSource config = new ConfigSource();
            IConfig startup = config.AddConfig("Startup");
            if (seedOar != null)
                startup.Set("seed_oar", seedOar);
            return config;
        }

        [Test]
        public void ItIsOffWhenTheSettingIsNotThere()
        {
            Assert.That(RegionSeeder.ArchivePath(ConfigWith(null)), Is.Null);
            Assert.That(RegionSeeder.ArchivePath(ConfigWith("")), Is.Null);
            Assert.That(RegionSeeder.ArchivePath(ConfigWith("   ")), Is.Null);
            Assert.That(RegionSeeder.ArchivePath(new ConfigSource()), Is.Null, "no [Startup] section at all");
        }

        [Test]
        public void ARelativePathIsReadFromTheConfigurationDirectoryAndAFullPathAsItIs()
        {
            string before = Environment.GetEnvironmentVariable("HALCYON_CONFIG_DIR");
            try
            {
                Environment.SetEnvironmentVariable("HALCYON_CONFIG_DIR", m_dir);
                Assert.That(RegionSeeder.ArchivePath(ConfigWith("seed/region-a.oar")), Is.EqualTo(Path.GetFullPath(Path.Combine(m_dir, "seed", "region-a.oar"))));
                Assert.That(RegionSeeder.ArchivePath(ConfigWith(m_oar)), Is.EqualTo(m_oar));
            }
            finally
            {
                Environment.SetEnvironmentVariable("HALCYON_CONFIG_DIR", before);
            }
        }

        [Test]
        public void OneArchiveCannotSeedTwoRegionsAndTheErrorNamesTheKey()
        {
            Assert.That(RegionSeeder.Problem(ConfigWith(m_oar), 2), Does.Contain("seed_oar"));
            Assert.That(RegionSeeder.Problem(ConfigWith(m_oar), 1), Is.Null);
            Assert.That(RegionSeeder.Problem(ConfigWith(m_oar), 0), Is.Null, "a process with no region has nothing to seed");
            Assert.That(RegionSeeder.Problem(ConfigWith(null), 2), Is.Null, "the key is not set: two regions are not this step's business");
        }

        [TestCase(1, TestName = "AMapLabRegionWithNoObjectsAtAllIsSeededOnceAndOnlyTheMarkerStopsTheSecondLoad")]
        [TestCase(0x0b, TestName = "AMapLabRegionWithObjectsIsSeededOnceAndTheMarkerStopsTheSecondLoad")]
        [TestCase(0x0c, TestName = "AMapLabRegionWithScriptedPhysicalObjectsIsSeededOnceAndTheMarkerStopsTheSecondLoad")]
        [TestCase(0x0d, TestName = "AMapLabRegionWithATexturedTerrainMaterialSetAndAnOverrideIsSeededOnceAndTheMarkerStopsTheSecondLoad")]
        public void AMapLabRegionIsSeededOnceAndTheMarkerStopsTheSecondLoad(int labNumber)
        {
            // The lab's region 01 has terrain and water and no objects (handoff brief 107): the seed condition "no objects" is true before and after the load, so the marker, written only after the store, is what must stop a second load.
            DirectoryInfo root = new DirectoryInfo(AppContext.BaseDirectory);
            while (root != null && !File.Exists(Path.Combine(root.FullName, "Halcyon.slnx")))
                root = root.Parent;
            Halcyon.SeedBuilder.LabBuilt lab = Halcyon.SeedBuilder.LabBuild.Build(Halcyon.SeedBuilder.LabWorld.ByNumber(labNumber), new Halcyon.SeedBuilder.ContentFiles(Path.Combine(root.FullName, "deploy", "compose", "seed")));
            string archive = Path.Combine(m_dir, "lab.oar");
            Halcyon.SeedBuilder.OarWriter.Write(archive, lab.Archive);

            UUID labId = lab.Region.Id;
            Scene first = NewScene(labId, new RecordingDataStore(), out _, out _);
            Scene second = null;
            try
            {
                ((TestCommunicationsManager)first.CommsManager).Profiles.Set(new UUID("5d8a2c10-0000-4000-8000-000000ac0001"), 0);
                ((TestCommunicationsManager)first.CommsManager).Profiles.Set(new UUID("5d8a2c10-0000-4000-8000-000000ac0002"), 0); // Test Friend, the owner of an object captured into region 0b (deploy/compose/seed/captured/)
                Assert.That(RegionSeeder.Seed(first, archive, m_dataDir), Is.EqualTo(SeedOutcome.Seeded));
                Assert.That(first.CountAllObjects(), Is.EqualTo(lab.Archive.Objects.Count));
                Assert.That(first.RegionInfo.RegionSettings.WaterHeight, Is.EqualTo(lab.Water));
                Assert.That(File.Exists(RegionSeeder.MarkerPath(m_dataDir, labId)), Is.True);

                // A new process on the same data directory: the region is empty again as far as the seeder can tell (no objects for region 01, a new region's terrain), and only the marker says it was used.
                second = NewScene(labId, new RecordingDataStore(), out _, out _);
                Assert.That(second.CountAllObjects(), Is.EqualTo(0));
                Assert.That(RegionSeeder.Seed(second, archive, m_dataDir), Is.EqualTo(SeedOutcome.AlreadySeeded));
                Assert.That(second.CountAllObjects(), Is.EqualTo(0), "nothing was loaded");
            }
            finally
            {
                SceneHelper.TearDownScene(first);
                if (second != null)
                    SceneHelper.TearDownScene(second);
            }
        }

        [Test]
        public void AnEmptyRegionIsSeededAndTheMarkerIsWritten()
        {
            Assert.That(m_target.CountAllObjects(), Is.EqualTo(0));

            SeedOutcome outcome = RegionSeeder.Seed(m_target, m_oar, m_dataDir);

            Assert.That(outcome, Is.EqualTo(SeedOutcome.Seeded));
            Assert.That(m_target.CountAllObjects(), Is.EqualTo(4));
            Assert.That(m_target.Heightmap[100, 100], Is.EqualTo(25.0 + (100 / 256.0)).Within(0.01), "the archive's terrain is in the region");
            Assert.That(File.Exists(Marker), Is.True);
            Assert.That(m_target.GetEntities().OfType<SceneObjectGroup>().Select(g => g.OwnerID), Has.All.EqualTo(m_owner), "an owner the grid knows keeps the objects");
        }

        [Test]
        public void ANoCopyObjectOfTheArchiveIsSeededToo()
        {
            // The seed is loaded with reassignment on (an owner the grid does not know becomes the estate owner), and that is what lets a no-copy object in: a load without it keeps no-copy
            // objects out of a region (the rule that stops a second load of an archive from copying them).
            RegionSeeder.Seed(m_target, m_oar, m_dataDir);

            Assert.That(m_target.GetEntities().OfType<SceneObjectGroup>().Select(g => g.Name), Does.Contain("no-copy"));
        }

        [Test]
        public void TheSeededObjectsAndTerrainAreInTheStoreBeforeTheMarkerSaysSo()
        {
            RegionSeeder.Seed(m_target, m_oar, m_dataDir);

            Assert.That(m_store.Stored, Has.Count.EqualTo(4), "the objects were persisted, not left for the next backup cycle");
            Tuple<double[,], int> stored = m_store.LastTerrain;
            Assert.That(stored.Item1, Is.Not.Null, "the terrain was persisted");
            Assert.That(stored.Item1[100, 100], Is.EqualTo(25.0 + (100 / 256.0)).Within(0.01));
        }

        [Test]
        public void AStoreThatRefusesTheObjectsLeavesNoMarkerSoTheNextStartTriesAgain()
        {
            m_store.Failing = true;

            SeedOutcome outcome = RegionSeeder.Seed(m_target, m_oar, m_dataDir);

            Assert.That(outcome, Is.EqualTo(SeedOutcome.Failed));
            Assert.That(File.Exists(Marker), Is.False);
        }

        [Test]
        public void ARestartDoesNotLoadItAgainWhateverTheRegionHoldsNow()
        {
            RegionSeeder.Seed(m_target, m_oar, m_dataDir);
            // A tester clears the region by hand, and the process restarts: the marker is what says the seed has been used.
            m_target.DeleteAllSceneObjects();
            Assert.That(m_target.CountAllObjects(), Is.EqualTo(0));

            SeedOutcome outcome = RegionSeeder.Seed(m_target, m_oar, m_dataDir);

            Assert.That(outcome, Is.EqualTo(SeedOutcome.AlreadySeeded));
            Assert.That(m_target.CountAllObjects(), Is.EqualTo(0));
        }

        [Test]
        public void TheMarkerAloneStopsTheLoadOnAnEmptyRegion()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Marker));
            File.WriteAllText(Marker, "");

            Assert.That(RegionSeeder.Seed(m_target, m_oar, m_dataDir), Is.EqualTo(SeedOutcome.AlreadySeeded));
            Assert.That(m_target.CountAllObjects(), Is.EqualTo(0));
        }

        [Test]
        public void AMarkerOfAnotherRegionDoesNotStopThisOne()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Marker));
            File.WriteAllText(Path.Combine(Path.GetDirectoryName(Marker), UUID.Random() + ".done"), "");

            Assert.That(RegionSeeder.Seed(m_target, m_oar, m_dataDir), Is.EqualTo(SeedOutcome.Seeded));
        }

        [Test]
        public void ObjectsAloneStopTheLoadAndNothingIsDeletedOrWritten()
        {
            SceneObjectPart mine = AddPart(m_target, "built by hand", UUID.Random());
            double before = m_target.Heightmap[5, 5];

            SeedOutcome outcome = RegionSeeder.Seed(m_target, m_oar, m_dataDir);

            Assert.That(outcome, Is.EqualTo(SeedOutcome.RegionHasContent));
            Assert.That(m_target.CountAllObjects(), Is.EqualTo(1));
            Assert.That(m_target.GetSceneObjectPart(mine.UUID), Is.Not.Null, "the object is still there");
            Assert.That(m_target.Heightmap[5, 5], Is.EqualTo(before), "the terrain is untouched too");
            Assert.That(File.Exists(Marker), Is.False, "a region that was skipped has not used the seed");
        }

        [Test]
        public void AnEditedTerrainAloneStopsTheLoad()
        {
            m_target.Heightmap[40, 40] = 77.0;

            SeedOutcome outcome = RegionSeeder.Seed(m_target, m_oar, m_dataDir);

            Assert.That(outcome, Is.EqualTo(SeedOutcome.RegionHasContent));
            Assert.That(m_target.Heightmap[40, 40], Is.EqualTo(77.0), "the tester's terrain is still there");
            Assert.That(m_target.CountAllObjects(), Is.EqualTo(0));
        }

        [Test]
        public void ATerrainThatWasStoredAndLoadedBackIsStillTheNewRegionsTerrain()
        {
            // The new region's terrain is stored when the region is first made and read back on every start; the read-back values may differ in the last digits.
            double[,] map = (double[,])m_target.Heightmap.GetDoubles().Clone();
            for (int x = 0; x < 256; x++)
                for (int y = 0; y < 256; y++)
                    map[x, y] = (float)map[x, y];
            m_target.Heightmap = new TerrainChannel(map);

            Assert.That(RegionSeeder.Seed(m_target, m_oar, m_dataDir), Is.EqualTo(SeedOutcome.Seeded));
        }

        [Test]
        public void AMissingArchiveIsOneFailureThatLeavesTheRegionAndNoMarker()
        {
            SeedOutcome outcome = RegionSeeder.Seed(m_target, Path.Combine(m_dir, "not-there.oar"), m_dataDir);

            Assert.That(outcome, Is.EqualTo(SeedOutcome.Failed));
            Assert.That(m_target.CountAllObjects(), Is.EqualTo(0));
            Assert.That(File.Exists(Marker), Is.False);
        }

        [Test]
        public void AnArchiveThatIsNotOneIsAFailureThatLeavesTheRegionAndNoMarker()
        {
            string junk = Path.Combine(m_dir, "junk.oar");
            File.WriteAllBytes(junk, new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10 });
            double before = m_target.Heightmap[5, 5];

            SeedOutcome outcome = RegionSeeder.Seed(m_target, junk, m_dataDir);

            Assert.That(outcome, Is.EqualTo(SeedOutcome.Failed));
            Assert.That(m_target.CountAllObjects(), Is.EqualTo(0));
            Assert.That(m_target.Heightmap[5, 5], Is.EqualTo(before));
            Assert.That(File.Exists(Marker), Is.False);
        }

        [Test]
        public void AFailedSeedCanBeFollowedByASuccessfulOne()
        {
            Assert.That(RegionSeeder.Seed(m_target, Path.Combine(m_dir, "not-there.oar"), m_dataDir), Is.EqualTo(SeedOutcome.Failed));

            Assert.That(RegionSeeder.Seed(m_target, m_oar, m_dataDir), Is.EqualTo(SeedOutcome.Seeded));
            Assert.That(m_target.CountAllObjects(), Is.EqualTo(4));
        }

        [Test]
        public void TheMarkerNamesTheArchiveFileAndNeverItsDirectory()
        {
            RegionSeeder.Seed(m_target, m_oar, m_dataDir);

            string text = File.ReadAllText(Marker);
            Assert.That(text, Does.Contain("world.oar"));
            Assert.That(text, Does.Not.Contain(m_dir));
        }
    }
}

using System;
using System.IO;
using System.Linq;
using Halcyon.ApplicationPlugins.SeedRegion;
using Halcyon.Configuration;
using Halcyon.Data.Null;
using Halcyon.Framework;
using Halcyon.Region.CoreModules.World.Land;
using Halcyon.Region.CoreModules.World.LightShare;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.SeedBuilder;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Simulator.Tests
{
    /// <summary>The map lab's land files (handoff brief 107, stage 2b) applied to a region by the start-up step that reads them: the parcels, their environments, the switch and 06's override are in the region and its stores.</summary>
    [TestFixture]
    [NonParallelizable]
    public sealed class MapLabLandApplyTests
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
            public void sendRegionInfoPacketToAll() { }
            public EstateResult EstateBanUser(UUID user, bool isBanned) { return EstateResult.Success; }
            public EstateResult EstateAllowUser(UUID user, bool isAllowed) { return EstateResult.Success; }
            public EstateResult EstateAllowGroup(UUID group, bool isAllowed) { return EstateResult.Success; }
            public EstateResult EstateQueryBannedUser(UUID user) { return EstateResult.Success; }
            public EstateResult EstateQueryAllowedUser(UUID user) { return EstateResult.Success; }
            public EstateResult EstateQueryAllowedGroup(UUID group) { return EstateResult.Success; }
        }

        private string m_dir, m_dataDir;
        private Scene m_scene;
        private LandManagementModule m_land;
        private ExtEnvironmentModule m_environment;
        private NullDataStore m_store;

        [SetUp]
        public void SetUp()
        {
            m_dir = Path.Combine(Path.GetTempPath(), "halcyon-lab-land-" + Guid.NewGuid().ToString("N"));
            m_dataDir = Path.Combine(m_dir, "data");
            Directory.CreateDirectory(m_dataDir);
            m_scene = SceneHelper.CreateFullScene(9273, 1000, 1000, UUID.Random(), "Lab land");
            m_scene.RegisterModuleInterface<IEstateModule>(new QuietEstateModule());
            m_land = new LandManagementModule();
            typeof(LandManagementModule).GetField("m_scene", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).SetValue(m_land, m_scene);
            m_scene.LandChannel = new LandChannel(m_scene, m_land);
            m_environment = new ExtEnvironmentModule();
            m_environment.Initialize(new ConfigSource());
            m_environment.AddRegion(m_scene);
            m_store = (NullDataStore)m_scene.StorageManager.DataStore;
            m_land.ResetSimLandObjects();
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(m_scene);
            if (Directory.Exists(m_dir))
                Directory.Delete(m_dir, true);
        }

        private LandSeedOutcome Seed(int number)
        {
            string path = Path.Combine(m_dir, "land.json");
            File.WriteAllText(path, LabLand.FileText(number));
            return RegionLandSeeder.Seed(m_scene, path, m_dataDir);
        }

        [TestCase(7, true)]
        [TestCase(8, false)]
        public void TheParcelRegionsFileIsAppliedWithItsParcelsItsEnvironmentsAndItsSwitch(int number, bool allowed)
        {
            Assert.That(Seed(number), Is.EqualTo(LandSeedOutcome.Seeded));

            Assert.That(m_land.AllParcels(), Has.Count.EqualTo(136));
            int[,] owners = new int[64, 64];
            foreach (ILandObject parcel in m_land.AllParcels())
            {
                bool[,] bitmap = parcel.getLandBitmap();
                for (int x = 0; x < 64; x++)
                    for (int y = 0; y < 64; y++)
                        if (bitmap[x, y])
                            owners[x, y]++;
            }
            foreach (int count in owners)
                Assert.That(count, Is.EqualTo(1), "the bitmaps cover all 4096 cells exactly once");

            Assert.That(m_land.AllParcels().Select(p => p.landData.GlobalID), Is.EquivalentTo(LabLand.Parcels(number).Select(p => p.Id)), "the manifest's parcel ids are the region's");
            ILandObject northEast = m_land.AllParcels().Single(p => p.landData.Name == "Map Lab NE");
            Assert.That(northEast.landData.IsGroupOwned, Is.True);
            Assert.That(northEast.landData.GroupID, Is.EqualTo(Halcyon.Data.TestGridData.GroupId(SeedIds.TestAccount)));

            Assert.That(m_store.LoadParcelExtEnvironments(m_scene.RegionInfo.RegionID), Has.Count.EqualTo(4 + 130), "the three quadrants, the stripe and the strip");
            Assert.That(m_environment.AllowParcelEnvironment, Is.EqualTo(allowed));
            Assert.That(m_land.GetLandObject(180f, 20f).landData.Name, Is.EqualTo("Map Lab SE"), "a point in the south-east quadrant");
            Assert.That(m_land.GetLandObject(180f, 50f).landData.Name, Is.EqualTo("Map Lab SE script-override parcel"), "x 176 to 196, y 48 to 68");
            Assert.That(m_land.GetLandObject(180f, 100f).landData.Name, Is.EqualTo("Map Lab SE"));
            Assert.That(m_land.GetLandObject(180f, 126f).landData.Name, Is.EqualTo("Map Lab SE murky stripe"));
        }

        [Test]
        public void RegionDusksFileLeavesOneParcelAndAnOverrideOfRedWaterFogOnTheRegionsEnvironment()
        {
            Assert.That(Seed(6), Is.EqualTo(LandSeedOutcome.Seeded));

            Assert.That(m_land.AllParcels().Single().landData.Name, Is.EqualTo("Map Lab Dusk"));
            Assert.That(m_store.LoadRegionExtEnvironment(m_scene.RegionInfo.RegionID).ScriptOverrides, Does.Contain("water_fog_color"));
            Assert.That(m_environment.AllowParcelEnvironment, Is.True, "06's file does not touch the switch");
        }
    }
}

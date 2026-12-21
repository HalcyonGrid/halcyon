using System;
using System.IO;
using System.Linq;
using System.Threading;
using Halcyon.Configuration;
using Halcyon.Framework;
using Halcyon.Physics;
using Halcyon.Physics.Manager;
using Halcyon.Region.CoreModules.World.Archiver;
using Halcyon.Region.CoreModules.World.Serializer;
using Halcyon.Region.CoreModules.World.Terrain;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// Brief 123, the owner's recording of 2026-12-21: after a region has had an archive loaded while it runs (the admin API's content load), an avatar walking on flat bare ground was lifted about 0.9 m, could
    /// not stand and bobbed between two heights. The load puts a new terrain channel into the scene (<c>TerrainModule.LoadFromStream</c> sets <c>Scene.Heightmap</c>); the physics scene kept the channel it was
    /// given at start-up, which the character's below-the-ground check (<c>JoltCharacter.CheckAvatarNotBelowGround</c>), the prims' ground heights and the wind read.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class TerrainLoadedWhileRunningTests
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

        private const float Old = 28f, New = 26.2f;
        private Scene m_scene;
        private ArchiverModule m_archiver;
        private TerrainModule m_terrain;
        private string m_dir;
        private long m_clock = 1000000;
        private uint m_frame = 1;

        [SetUp]
        public void SetUp()
        {
            m_dir = Path.Combine(Path.GetTempPath(), "halcyon-terrainload-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(m_dir);
            var config = new ConfigSource();
            config.AddConfig("Startup");
            m_scene = SceneHelper.CreateFullScene(9002, 1000, 1000);
            m_terrain = new TerrainModule();
            m_terrain.Initialize(config);
            m_terrain.AddRegion(m_scene);
            new SerializerModule().Initialize(m_scene, config);
            m_scene.RegisterModuleInterface<IEstateModule>(new QuietEstateModule());
            m_archiver = new ArchiverModule();
            m_archiver.Initialize(m_scene, config);
            Physics.CharacterClock = () => (ulong)Interlocked.Read(ref m_clock);
        }

        [TearDown]
        public void TearDown()
        {
            m_archiver.Close();
            SceneHelper.TearDownScene(m_scene);
            if (Directory.Exists(m_dir)) Directory.Delete(m_dir, true);
        }

        private JoltScene Physics => (JoltScene)m_scene.PhysicsScene;

        private void SetAll(double height)
        {
            for (int x = 0; x < 256; x++)
                for (int y = 0; y < 256; y++)
                    m_scene.Heightmap[x, y] = height;
        }

        private void Step(int frames)
        {
            using (ManualResetEventSlim done = new ManualResetEventSlim())
            {
                Physics.QueueCommand(new Halcyon.Physics.Commands.GenericSyncCmd(scene =>
                {
                    for (int i = 0; i < frames; i++)
                    {
                        Interlocked.Add(ref m_clock, JoltScene.TIMESTEP);
                        scene.Simulate(JoltScene.TIMESTEP_IN_SECONDS, JoltScene.TIMESTEP, m_frame++, false);
                    }

                    done.Set();
                }));
                Assert.That(done.Wait(30000), Is.True);
            }
        }

        /// <summary>A region at 28 m whose archive holds land at 26.2 m, loaded while it runs: the physics reads the new land.</summary>
        private string LoadAnArchiveWithOtherLand()
        {
            SetAll(New);
            string oar = Path.Combine(m_dir, "region.oar");
            m_archiver.SaveArchiveAsync(oar, false, null, false, CancellationToken.None).GetAwaiter().GetResult();
            SetAll(Old);
            Physics.SetTerrain(m_scene.Heightmap.GetFloatsSerialized(), 100);
            Step(2);

            m_archiver.LoadArchive(oar, false, false, null, CancellationToken.None, () => true, null, ArchiveLimits.Default);
            m_scene.EventManager.TriggerTerrainTick();   // the scene's terrain tick, which puts the channel into the physics
            Step(2);
            return oar;
        }

        [Test]
        public void AnArchiveLoadedWhileRunningLeavesThePhysicsSceneTheNewTerrainChannel()
        {
            LoadAnArchiveWithOtherLand();

            Assert.That(m_scene.Heightmap[128, 128], Is.EqualTo(New).Within(0.001), "the scene has the archive's land");
            Assert.That(Physics.RayCastWorld(new Vector3(128f, 128f, 60f), new Vector3(0f, 0f, -1f), 100f, 1)[0].Position.Z, Is.EqualTo(New).Within(0.01f), "and so has the physics' height field");
            Assert.That(Physics.TerrainChannel, Is.SameAs(m_scene.Heightmap), "the heights the physics reads for its checks are the scene's, not those of the channel the region started with");
        }

        [Test]
        public void AnAvatarStandsOnTheLandOfAnArchiveLoadedWhileRunning()
        {
            LoadAnArchiveWithOtherLand();

            var client = new MockClientAPI { AgentId = UUID.Random() };
            var presence = new ScenePresence(m_scene, 256f, client) { UUID = client.AgentId, IsChildAgent = false };
            presence.Appearance = new AvatarAppearance(UUID.Zero, null, null, AvatarAppearance.GetDefaultVisualParams());
            presence.AbsolutePosition = new Vector3(128f, 128f, New + 2f);
            presence.AddToPhysicalScene(false);
            float lowest = float.MaxValue, highest = float.MinValue;
            for (int i = 0; i < 300; i++)
            {
                Step(1);
                if (i > 100)
                {
                    lowest = Math.Min(lowest, presence.PhysicsActor.Position.Z);
                    highest = Math.Max(highest, presence.PhysicsActor.Position.Z);
                }
            }

            float stand = New + presence.PhysicsActor.Size.Z / 2f;
            Assert.That(highest, Is.EqualTo(stand).Within(0.05f), "it stands on the new land and is not lifted to the old land's height (28 m + half its height)");
            Assert.That(highest - lowest, Is.LessThan(0.02f), "and does not bob");
        }
    }
}

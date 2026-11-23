using System.IO;
using Halcyon.Configuration;
using Halcyon.Framework;
using Halcyon.Region.CoreModules.World.Terrain;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests.Terrain
{
    /// <summary>
    /// Issue #89: terrain loaded from a file bumped where the new ground was flat. A loader builds the channel by setting each height, and setting a height marks its patch
    /// as changed only when the height differs from the channel's empty zero, so a patch of exactly zero was never marked: the viewers kept the old ground in it and, when
    /// the whole file was flat at zero, nothing at all was sent and the physics terrain was not replaced. A loaded terrain marks every patch.
    /// </summary>
    [TestFixture]
    public class TerrainFileLoadTests
    {
        private Scene m_scene;
        private TerrainModule m_terrain;

        [SetUp]
        public void SetUp()
        {
            m_scene = SceneHelper.CreateFullScene(0, 1000, 1000);
            m_terrain = new TerrainModule();
            ConfigSource config = new ConfigSource();
            config.AddConfig("Startup");
            m_terrain.Initialize(config);
            m_terrain.AddRegion(m_scene);
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(m_scene);
        }

        private void Fill(double height)
        {
            for (int x = 0; x < 256; x++)
                for (int y = 0; y < 256; y++)
                    m_scene.Heightmap[x, y] = height;
        }

        private float GroundAt(float x, float y)
        {
            // through the physics thread's queue, behind the terrain command the tick queued
            var hits = m_scene.PhysicsScene.RayCastWorld(new Vector3(x, y, 200f), new Vector3(0f, 0f, -1f), 300f, 1);
            Assert.That(hits, Has.Count.EqualTo(1));
            return hits[0].Position.Z;
        }

        [Test]
        public void AFlatTerrainOfZeroLoadedOverHighGroundReplacesTheGroundInPhysics()
        {
            Fill(0.0);
            MemoryStream flat = new MemoryStream();
            m_terrain.SaveToStream("flat.r32", flat);
            Fill(30.0);
            m_scene.PhysicsScene.SetTerrain(m_scene.Heightmap.GetFloatsSerialized(), 5);
            Assert.That(GroundAt(100f, 100f), Is.EqualTo(30f).Within(0.5f), "the setup: the ground is at 30");

            m_terrain.LoadFromStream("flat.r32", new MemoryStream(flat.ToArray()));
            m_scene.EventManager.TriggerTerrainTick();

            Assert.That(m_scene.Heightmap[100, 100], Is.EqualTo(0.0).Within(0.01));
            Assert.That(GroundAt(100f, 100f), Is.EqualTo(0f).Within(0.5f), "the physics ground is the loaded terrain, not the old one");
        }

        [Test]
        public void ATileLoadedFromALargerFileIsSentAndPutIntoPhysicsAndAZeroPatchIsNotSkipped()
        {
            string path = Path.Combine(Path.GetTempPath(), "halcyon-tile-" + System.Guid.NewGuid().ToString("N") + ".r32");
            try
            {
                // one region's tile: the left half 20 m, the right half exactly zero
                using (BinaryWriter file = new BinaryWriter(File.Create(path)))
                    for (int y = 0; y < 256; y++)
                        for (int x = 0; x < 256; x++)
                            file.Write(x < 128 ? 20f : 0f);
                Fill(30.0);
                m_scene.PhysicsScene.SetTerrain(m_scene.Heightmap.GetFloatsSerialized(), 5);

                bool loaded = m_terrain.LoadFromFile(path, 1, 1, (int)m_scene.RegionInfo.RegionLocX, (int)m_scene.RegionInfo.RegionLocY);
                m_scene.EventManager.TriggerTerrainTick();

                Assert.That(loaded, Is.True);
                Assert.That(GroundAt(50f, 100f), Is.EqualTo(20f).Within(0.5f), "the tile is in physics (the load did not ask for it before)");
                Assert.That(GroundAt(200f, 100f), Is.EqualTo(0f).Within(0.5f), "and the part of it that is exactly zero");
            }
            finally
            {
                File.Delete(path);
            }
        }
    }
}

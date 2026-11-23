using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Halcyon.Configuration;
using Halcyon.Framework;
using Halcyon.Region.CoreModules.World.Terrain;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NSubstitute;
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
        private ISceneView m_sceneView;

        [SetUp]
        public void SetUp()
        {
            m_scene = SceneHelper.CreateFullScene(0, 1000, 1000);
            m_terrain = new TerrainModule();
            ConfigSource config = new ConfigSource();
            config.AddConfig("Startup");
            m_terrain.Initialize(config);
            m_terrain.AddRegion(m_scene);

            // an avatar in the region, whose scene view is told which terrain patches to send (the constructor the tests use makes no scene view)
            m_sceneView = Substitute.For<ISceneView>();
            UUID agent = UUID.Random();
            MockClientAPI client = new MockClientAPI { AgentId = agent, Scene = m_scene };
            ScenePresence presence = new ScenePresence(m_scene, 256f, client) { UUID = agent, LocalId = 4242, IsChildAgent = false, Appearance = new AvatarAppearance(agent) };
            typeof(ScenePresence).GetField("m_sceneView", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).SetValue(presence, m_sceneView);
            m_scene.SceneContents.AddScenePresence(presence);
        }

        /// <summary>The terrain patches (x, y) the viewers were told to take since the last call.</summary>
        private List<(int X, int Y)> PatchesSent()
        {
            List<(int, int)> patches = m_sceneView.ReceivedCalls()
                .Where(c => c.GetMethodInfo().Name == nameof(ISceneView.TerrainPatchUpdated))
                .Select(c => ((int)c.GetArguments()[1], (int)c.GetArguments()[2])).ToList();
            m_sceneView.ClearReceivedCalls();
            return patches;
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

            PatchesSent();
            m_terrain.LoadFromStream("flat.r32", new MemoryStream(flat.ToArray()));
            m_scene.EventManager.TriggerTerrainTick();

            Assert.That(PatchesSent().Distinct().Count(), Is.EqualTo(256), "every patch is sent to the viewers, those that equal the empty channel's zero too");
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
                PatchesSent();

                bool loaded = m_terrain.LoadFromFile(path, 1, 1, (int)m_scene.RegionInfo.RegionLocX, (int)m_scene.RegionInfo.RegionLocY);
                m_scene.EventManager.TriggerTerrainTick();

                Assert.That(loaded, Is.True);
                List<(int X, int Y)> sent = PatchesSent();
                Assert.That(sent.Where(p => p.X >= 8).Select(p => p).Distinct().Count(), Is.EqualTo(8 * 16), "the patches of the part that is exactly zero are sent to the viewers (the old ground was 30 m there)");
                Assert.That(sent.Distinct().Count(), Is.EqualTo(256));
                Assert.That(GroundAt(50f, 100f), Is.EqualTo(20f).Within(0.5f), "the tile is in physics (the load did not ask for it before)");
                Assert.That(GroundAt(200f, 100f), Is.EqualTo(0f).Within(0.5f), "and the part of it that is exactly zero");
            }
            finally
            {
                File.Delete(path);
            }
        }

        [Test]
        public void AWholeFileOfZeroLoadedOverHighGroundIsSentToTheViewers()
        {
            string path = Path.Combine(TestTemp.NewDirectory("terrain"), "flat.r32");
            using (BinaryWriter file = new BinaryWriter(File.Create(path)))
                for (int i = 0; i < 256 * 256; i++)
                    file.Write(0f);
            Fill(30.0);
            PatchesSent();

            m_terrain.LoadFromFile(path);
            m_scene.EventManager.TriggerTerrainTick();

            Assert.That(PatchesSent().Distinct().Count(), Is.EqualTo(256));
            Assert.That(m_scene.Heightmap[100, 100], Is.EqualTo(0.0).Within(0.01));
        }

        /// <summary>A loader whose channel is as empty as the one a loader fills: all zero, no patch marked. What it loads is the same wherever the file's heights land.</summary>
        private sealed class ZeroLoader : ITerrainLoader
        {
            public string FileExtension { get { return ".zeros"; } }
            public ITerrainChannel LoadFile(string filename) { return new TerrainChannel(true); }
            public ITerrainChannel LoadFile(string filename, int fileStartX, int fileStartY, int fileWidth, int fileHeight, int sectionWidth, int sectionHeight) { return new TerrainChannel(true); }
            public ITerrainChannel LoadStream(Stream stream) { return new TerrainChannel(true); }
            public void SaveFile(string filename, ITerrainChannel map) { }
            public void SaveStream(Stream stream, ITerrainChannel map) { }
        }

        private void RegisterZeroLoader()
        {
            var loaders = (Dictionary<string, ITerrainLoader>)typeof(TerrainModule).GetField("m_loaders", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).GetValue(m_terrain);
            loaders[".zeros"] = new ZeroLoader();
        }

        [Test]
        public void EveryLoadPathMarksEveryPatchOfWhatItLoadedWhateverTheLoaderMarked()
        {
            // Each path is asked for the patches it sent after its own load: the loaded channel is untouched by the loader, so only the load's own marking can have changed it.
            RegisterZeroLoader();
            Fill(30.0);
            PatchesSent();

            m_terrain.LoadFromStream("a.zeros", new MemoryStream(new byte[1]));
            m_scene.EventManager.TriggerTerrainTick();
            Assert.That(PatchesSent().Distinct().Count(), Is.EqualTo(256), "a stream");

            Fill(30.0);
            PatchesSent();
            m_terrain.LoadFromFile("a.zeros");
            m_scene.EventManager.TriggerTerrainTick();
            Assert.That(PatchesSent().Distinct().Count(), Is.EqualTo(256), "a file");

            Fill(30.0);
            PatchesSent();
            Assert.That(m_terrain.LoadFromFile("a.zeros", 1, 1, (int)m_scene.RegionInfo.RegionLocX, (int)m_scene.RegionInfo.RegionLocY), Is.True);
            m_scene.EventManager.TriggerTerrainTick();
            Assert.That(PatchesSent().Distinct().Count(), Is.EqualTo(256), "a tile of a larger file");
        }
    }
}

using System;
using System.IO;
using Halcyon.Configuration;
using Halcyon.Framework;
using Halcyon.Region.CoreModules.World.Terrain;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using NUnit.Framework;

namespace Halcyon.Region.Tests.CoreModules
{
    /// <summary>
    /// The terrain operations the console's <c>terrain</c> commander and the admin API's terrain routes share (ADR 0037 decision 1, brief 43 stage 3): extracted from the commander's handlers into methods of
    /// <see cref="ITerrainModule"/>, with the commander calling them. A save goes through a temporary file, so a failed save leaves nothing under the name.
    /// </summary>
    [TestFixture]
    public class TerrainOperationTests
    {
        private Scene m_scene;
        private TerrainModule m_terrain;
        private string m_dir;

        [SetUp]
        public void SetUp()
        {
            m_dir = Path.Combine(Path.GetTempPath(), "halcyon-terrain-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(m_dir);
            m_scene = SceneHelper.CreateFullScene(9000, 1000, 1000);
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
            if (Directory.Exists(m_dir))
                Directory.Delete(m_dir, true);
        }

        private ITerrainModule Terrain
        {
            get { return m_terrain; }
        }

        private double At(int x, int y)
        {
            return m_scene.Heightmap[x, y];
        }

        [Test]
        public void FillSetsEveryHeightAndElevateLowerAndMultiplyAreArithmetic()
        {
            Terrain.Fill(21.0);
            Assert.That((At(0, 0), At(100, 200), At(255, 255)), Is.EqualTo((21.0, 21.0, 21.0)));

            Terrain.Elevate(4.5);
            Assert.That(At(7, 7), Is.EqualTo(25.5));
            Terrain.Lower(0.5);
            Assert.That(At(7, 7), Is.EqualTo(25.0));
            Terrain.Multiply(2);
            Assert.That(At(7, 7), Is.EqualTo(50.0));
        }

        [Test]
        public void FlipMirrorsAboutTheNamedAxisAndAnythingElseChangesNothing()
        {
            Terrain.Fill(1.0);
            m_scene.Heightmap[0, 5] = 7.0;

            Assert.That(Terrain.Flip("x"), Is.True);
            Assert.That(At(255, 5), Is.EqualTo(7.0));
            Assert.That(At(0, 5), Is.EqualTo(1.0));

            Assert.That(Terrain.Flip("Y"), Is.True);
            Assert.That(At(255, 250), Is.EqualTo(7.0), "the Y flip mirrors the row too (upper case works)");

            double before = At(255, 250);
            Assert.That(Terrain.Flip("z"), Is.False);
            Assert.That(Terrain.Flip(null), Is.False);
            Assert.That(At(255, 250), Is.EqualTo(before));
        }

        [Test]
        public void RescaleFitsTheHeightsBetweenTwoValuesAndAFlatTerrainIsRefusedAndUnchanged()
        {
            Terrain.Fill(10.0);
            Assert.Throws<TerrainException>(() => Terrain.Rescale(0, 100), "a flat heightmap has nothing to stretch");
            Assert.That(At(3, 3), Is.EqualTo(10.0), "and is left as it was");

            m_scene.Heightmap[0, 0] = 20.0;
            m_scene.Heightmap[1, 1] = 5.0;
            Terrain.Rescale(0, 100);
            Assert.That(At(1, 1), Is.EqualTo(0.0).Within(0.001));
            Assert.That(At(0, 0), Is.EqualTo(100.0).Within(0.001));

            Terrain.Rescale(7, 7);
            Assert.That(At(50, 50), Is.EqualTo(7.0), "equal limits flatten the terrain at that height");
        }

        [Test]
        public void BakeSavesTheRevertMapAndRevertPutsItBack()
        {
            Terrain.Fill(12.0);
            Terrain.Bake();
            Terrain.Fill(40.0);

            Terrain.Revert();

            Assert.That(At(10, 10), Is.EqualTo(12.0));
        }

        [Test]
        public void ASaveIsAtomicAndARoundTripKeepsTheHeights()
        {
            Terrain.Fill(18.0);
            m_scene.Heightmap[4, 9] = 33.0;
            string path = Path.Combine(m_dir, "terrain.r32");

            Terrain.SaveToFile(path, false);

            Assert.That(File.Exists(path), Is.True);
            Assert.That(Directory.GetFiles(m_dir, AtomicFile.TemporaryPrefix + "*"), Is.Empty);

            Terrain.Fill(1.0);
            Terrain.LoadFromFile(path);
            Assert.That(At(4, 9), Is.EqualTo(33.0).Within(0.01));
            Assert.That(At(100, 100), Is.EqualTo(18.0).Within(0.01));
        }

        [Test]
        public void ASaveWithoutOverwriteNeverReplacesAndAnUnknownExtensionIsAnErrorWithNothingCreated()
        {
            string path = Path.Combine(m_dir, "taken.r32");
            File.WriteAllText(path, "the first file");

            Assert.Throws<IOException>(() => Terrain.SaveToFile(path, false));
            Assert.That(File.ReadAllText(path), Is.EqualTo("the first file"));
            Assert.That(Directory.GetFiles(m_dir, AtomicFile.TemporaryPrefix + "*"), Is.Empty);

            Terrain.SaveToFile(path, true);
            Assert.That(new FileInfo(path).Length, Is.GreaterThan("the first file".Length));

            Assert.Throws<TerrainException>(() => Terrain.SaveToFile(Path.Combine(m_dir, "terrain.xyz"), true));
            Assert.That(File.Exists(Path.Combine(m_dir, "terrain.xyz")), Is.False);
            Assert.That(Directory.GetFiles(m_dir, AtomicFile.TemporaryPrefix + "*"), Is.Empty);
        }

        [Test]
        public void ATileLoadSaysWhenTheRegionIsNotInTheTile()
        {
            string path = Path.Combine(m_dir, "big.r32");
            Terrain.SaveToFile(path, true);

            Assert.That(Terrain.LoadFromFile(path, 1, 1, 5000, 5000), Is.False, "this region is not inside a tile that starts at 5000,5000: nothing was loaded");
        }

        [Test]
        public void AFailureToWriteIsATerrainWriteExceptionAndNotTheNoFormatError()
        {
            // A directory that is not there: the format is fine, the file cannot be written.
            string path = Path.Combine(m_dir, "missing", "terrain.r32");

            TerrainWriteException error = Assert.Throws<TerrainWriteException>(() => Terrain.SaveToFile(path, true));

            Assert.That(error.Message, Does.Not.Contain("no file format"));
            Assert.That(error, Is.InstanceOf<TerrainException>(), "the console's handler sees the exception it always did");
            Assert.That(Directory.GetFiles(m_dir, AtomicFile.TemporaryPrefix + "*", SearchOption.AllDirectories), Is.Empty);
        }
    }
}

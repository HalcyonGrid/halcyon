using System;
using System.Threading;
using LibreMetaverse;
using NUnit.Framework;
using Halcyon.Configuration;
using Halcyon.Framework;

namespace Halcyon.Physics.Tests
{
    /// <summary>
    /// A prim made physical is lifted to 0.1 m over the ground when it touches the ground, is in it or is under it, and only then. The ground is the physics terrain: flat triangles between the heightmap's
    /// vertices. What is tested is the prim's own shape, not its bounding box or the heightmap vertices round it: on a cliff or a slope the next vertex, or the ground under a corner of a tilted
    /// prim's box, can stand metres higher than the ground the prim is on.
    /// </summary>
    public partial class JoltPrimTests
    {
        /// <summary>A scene whose heightmap vertex (x, y) is <paramref name="height"/>(x, y), in the physics and in the terrain channel the prims read.</summary>
        private void RecreateWithHeightmap(Func<int, int, float> height)
        {
            m_scene.Dispose();

            m_scene = new JoltScene();
            m_scene.Initialize(Halcyon.Testing.SceneHelper.SmallJoltLimits(new ConfigSource()), UUID.Random());
            m_scene.CharacterClock = () => (ulong)Interlocked.Read(ref m_clock);
            m_scene.WallClock = () => new DateTime(2026, 1, 1).AddMilliseconds(Interlocked.Read(ref m_clock));
            float[] heights = new float[RegionSize * RegionSize];
            double[,] map = new double[RegionSize, RegionSize];
            for (int x = 0; x < RegionSize; x++)
                for (int y = 0; y < RegionSize; y++)
                {
                    heights[y * RegionSize + x] = height(x, y);
                    map[x, y] = height(x, y);
                }

            m_scene.SetStartupTerrain(heights, 1);
            m_scene.TerrainChannel = new Halcyon.Region.Framework.Scenes.TerrainChannel(map);
            m_scene.RegionSettings = new RegionSettings { WaterHeight = -10.0 };
        }

        /// <summary>
        /// A tilted 0.5 m cube resting at the foot of a cliff (the vertices at x = 71 are 6.18 m, those at x = 72 are 21.27 m), as a large local grid's map lab captured it. Its bounding box reaches
        /// x = 71.96, where the ground stands higher than the box's bottom, but the cube itself is over the ground: it stays where it was put.
        /// </summary>
        [Test]
        public void ATiltedPhysicalCubeOverTheGroundAtTheFootOfACliffStaysWhereItWasPut()
        {
            RecreateWithHeightmap((x, y) => x <= 71 ? 6.18f : 21.27f);
            Vector3 at = new Vector3(71.525406f, 86.58721f, 19.96839f);
            Quaternion tilt = Quaternion.Normalize(new Quaternion(-0.8857044f, 0.07077753f, 0.34233195f, -0.30549493f));

            JoltPrim cube = AddBox(at, new Vector3(0.5f, 0.5f, 0.5f), JoltScene.AddPrimShapeFlags.Physical, null, tilt);

            Assert.That(cube.Position.Z, Is.EqualTo(at.Z).Within(0.001f));
        }

        /// <summary>
        /// A 2 m box on a slope rising 0.5 m per metre in x, put with its bottom under the ground: it is lifted to 0.1 m over the highest ground under it, at its uphill edge (x = 101.5, 50.75 m),
        /// not to the next vertex uphill (x = 102, 51 m).
        /// </summary>
        [Test]
        public void APhysicalBoxUnderTheGroundOnASlopeIsLiftedToTheGroundUnderItsUphillEdge()
        {
            RecreateWithHeightmap((x, y) => 0.5f * x);

            JoltPrim box = AddPhysicalBox(new Vector3(100.5f, 128.5f, 50f), new Vector3(2f, 2f, 1f));

            // Within 0.03 m: the physics rounds a box's edges a little and stores the terrain's heights to a few centimetres.
            Assert.That(box.Position.Z, Is.EqualTo(50.75f + 0.5f + 0.1f).Within(0.03f));
        }

        /// <summary>A 4 m box over a single raised vertex (30 m, the land round it 20 m) inside its footprint: the peak is the highest ground under it, and it is lifted over the peak.</summary>
        [Test]
        public void APhysicalBoxOverAPeakInsideItsFootprintIsLiftedOverThePeak()
        {
            RecreateWithHeightmap((x, y) => x == 130 && y == 130 ? 30f : 20f);

            JoltPrim box = AddPhysicalBox(new Vector3(130.3f, 129.8f, 23f), new Vector3(4f, 4f, 2f));

            // Within 0.03 m: the physics terrain stores its heights to a few centimetres.
            Assert.That(box.Position.Z, Is.EqualTo(30f + 1f + 0.1f).Within(0.03f));
        }

        /// <summary>A box wholly under level ground, touching none of its surface, is lifted out to 0.1 m over it.</summary>
        [Test]
        public void APhysicalBoxBuriedUnderTheGroundIsLiftedOutOfIt()
        {
            JoltPrim box = AddPhysicalBox(new Vector3(64.5f, 64.5f, Ground - 5f), new Vector3(1f, 1f, 1f));

            Assert.That(box.Position.Z, Is.EqualTo(Ground + 0.5f + 0.1f).Within(0.03f));
        }

        /// <summary>A box set on level ground, touching it, is lifted to 0.1 m over it, and falls back.</summary>
        [Test]
        public void APhysicalBoxTouchingTheGroundIsLiftedOverIt()
        {
            JoltPrim box = AddPhysicalBox(new Vector3(64.5f, 64.5f, Ground + 0.5f), new Vector3(1f, 1f, 1f));

            Assert.That(box.Position.Z, Is.EqualTo(Ground + 0.5f + 0.1f).Within(0.03f));
        }

        /// <summary>A box 0.1 m over level ground is not moved.</summary>
        [Test]
        public void APhysicalBoxOverLevelGroundIsNotMoved()
        {
            JoltPrim box = AddPhysicalBox(new Vector3(64.5f, 64.5f, Ground + 0.6f), new Vector3(1f, 1f, 1f));

            Assert.That(box.Position.Z, Is.EqualTo(Ground + 0.6f).Within(0.001f));
        }
    }
}

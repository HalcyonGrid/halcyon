using System;
using Halcyon.Configuration;
using Halcyon.Framework;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Physics.Tests
{
    /// <summary>
    /// Brief 79c stage 2 (ADR physics/0007 item 6): the air model's air velocity is the region's wind field as the vehicles read it (the three zones, bilinear in 16 m cells, no height profile),
    /// and what a still body, a light one and a balloon do in it.
    /// </summary>
    public partial class JoltPrimTests
    {
        /// <summary>A 16 x 16 field of one value.</summary>
        private static Vector2[] Uniform(float x, float y)
        {
            Vector2[] cells = new Vector2[256];
            for (int i = 0; i < cells.Length; i++) cells[i] = new Vector2(x, y);
            return cells;
        }

        /// <summary>Gives the scene a wind: the same ground and aloft field, no currents, a terrain whose highest point in every cell is 0 m above the water.</summary>
        private void SetWind(float x, float y)
        {
            Vector2[] field = Uniform(x, y);
            m_scene.SendPhysicsWindData(Uniform(0f, 0f), field, field, new float[256], new float[256]);
            Step(1);
        }

        private System.Numerics.Vector3 AirAt(float x, float y, float z)
        {
            System.Numerics.Vector3 v = default;
            RunSync(scene => v = scene.AirVelocityAt(new System.Numerics.Vector3(x, y, z)));
            return v;
        }

        /// <summary>No field has been given: the air is still.</summary>
        [Test]
        public void TheAirIsStillUntilAFieldIsGiven()
        {
            Assert.That(AirAt(100f, 100f, Ground + 50f), Is.EqualTo(System.Numerics.Vector3.Zero));
        }

        /// <summary>
        /// The zones are the vehicles': a point up to the water's height + the cell's highest terrain + its range (at least 15 m) reads the ground field, above it the field aloft.
        /// The water stands at 10 m; the cell's terrain reaches 6 m above it and its range is 20 m, so the ground field reaches 36 m.
        /// </summary>
        [Test]
        public void TheGroundFieldReachesTheBoundaryAndTheFieldAloftIsAboveIt()
        {
            float[] ranges = new float[256], tops = new float[256];
            int cell = 6 * 16 + 6;   // the cell of x, y 96 to 112
            ranges[cell] = 20f;
            tops[cell] = 6f;
            m_scene.SendPhysicsWindData(Uniform(0f, 0f), Uniform(1f, 0f), Uniform(0f, 3f), ranges, tops);
            Step(1);

            Assert.That(AirAt(100f, 100f, 30f), Is.EqualTo(new System.Numerics.Vector3(1f, 0f, 0f)), "under the boundary: the ground field");
            Assert.That(AirAt(100f, 100f, 40f), Is.EqualTo(new System.Numerics.Vector3(0f, 3f, 0f)), "over it: the field aloft");
            Assert.That(AirAt(20f, 20f, 20f), Is.EqualTo(new System.Numerics.Vector3(1f, 0f, 0f)), "a flat cell: the range is at least 15 m, so 25 m is the ground's");
            Assert.That(AirAt(20f, 20f, 30f), Is.EqualTo(new System.Numerics.Vector3(0f, 3f, 0f)), "and 30 m is aloft");
        }

        /// <summary>The field is read bilinearly from the four cells round the point, as the vehicles read it.</summary>
        [Test]
        public void TheFieldIsBilinear()
        {
            Vector2[] ground = new Vector2[256];
            for (int y = 0; y < 16; y++)
                for (int x = 0; x < 16; x++)
                    ground[y * 16 + x] = new Vector2(x, 10f * y);   // east speed grows with the column, north speed with the row
            m_scene.SendPhysicsWindData(Uniform(0f, 0f), ground, ground, new float[256], new float[256]);
            Step(1);

            // 4 m east and 8 m north of the corner of cell (5, 3): a quarter of the way to the next column, half way to the next row
            System.Numerics.Vector3 v = AirAt(5 * 16 + 4f, 3 * 16 + 8f, Ground + 1f);
            Assert.That(v.X, Is.EqualTo(5.25f).Within(1e-4f));
            Assert.That(v.Y, Is.EqualTo(35f).Within(1e-3f));
            Assert.That(v.Z, Is.EqualTo(0f));
        }

        /// <summary>The wind does not blow a body that rests: a wooden box on the ground in a 2 m/s wind stays where it is (spike S6).</summary>
        [Test]
        public void ARestingWoodBoxDoesNotMoveInTheDefaultWind()
        {
            SetWind(2f, 0f);
            JoltPrim box = AddPhysicalBox(new Vector3(100f, 100f, Ground + 0.25f), new Vector3(0.5f, 0.5f, 0.5f));
            WaitFor(box);
            Seconds(3f);
            Vector3 settled = PositionOf(box);
            Seconds(6f);

            Assert.That((PositionOf(box) - settled).Length(), Is.LessThan(0.02f));
        }

        /// <summary>A sheet dropped from 30 m lands further downwind than in still air (spike S6 measured 0.29 m for its sheet; this lighter, smaller one 0.09 m).</summary>
        [Test]
        public void AFallingSheetDriftsDownwind()
        {
            Vector3 start = new Vector3(100f, 100f, Ground + 30f);
            JoltPrim still = AddBox(start, new Vector3(0.5f, 0.5f, 0.01f), JoltScene.AddPrimShapeFlags.Physical, Dense(600f));
            WaitFor(still);
            Seconds(8f);
            float stillDrift = PositionOf(still).X - start.X;

            RecreateScene();
            SetWind(2f, 0f);
            JoltPrim windy = AddBox(start, new Vector3(0.5f, 0.5f, 0.01f), JoltScene.AddPrimShapeFlags.Physical, Dense(600f));
            WaitFor(windy);
            Seconds(8f);
            float windyDrift = PositionOf(windy).X - start.X;

            TestContext.Out.WriteLine("sheet drift: still " + stillDrift + " m, in a 2 m/s wind " + windyDrift + " m");
            Assert.That(windyDrift - stillDrift, Is.GreaterThan(0.05f).And.LessThan(1.5f));
        }

        /// <summary>A balloon hanging in the air by a scripted buoyancy of 1 drifts with a 2 m/s wind (spike S6: 8.8 m in 6 s).</summary>
        [Test]
        public void ABalloonDriftsWithTheWind()
        {
            SetWind(2f, 0f);
            Vector3 start = new Vector3(100f, 100f, Ground + 40f);
            JoltPrim balloon = AddShapedPrim(PrimitiveBaseShape.CreateBox(), start, new Vector3(1f, 1f, 1f), true, Dense(1.2f));
            WaitFor(balloon);
            balloon.Buoyancy = 1.0f;
            WaitFor(balloon);
            Seconds(6f);

            float drift = PositionOf(balloon).X - start.X;
            TestContext.Out.WriteLine("balloon drifted " + drift + " m in 6 s");
            Assert.That(drift, Is.GreaterThan(3f).And.LessThan(13f));
        }
    }
}

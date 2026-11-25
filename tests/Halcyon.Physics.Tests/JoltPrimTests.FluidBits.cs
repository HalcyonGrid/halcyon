using System;
using Halcyon.Framework;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Physics.Tests
{
    /// <summary>
    /// Brief 81 item 1 (ADR physics/0007 item 6 as amended): the bits of the fluid model, each against the physics. Each bit switches only its own effect; a body is given one bit (or a few) by switching
    /// every other defined bit off. The wind and the current act through the faces' drag (the flow's velocity is an input of the drag), so on their own they push and carry nothing; the tests say so.
    /// </summary>
    public partial class JoltPrimTests
    {
        private const int NoBits = 0;

        /// <summary>Leaves only the given bits on.</summary>
        private static void Only(JoltPrim prim, int bits)
        {
            prim.SetFluidModel(FluidBits.Defined & ~bits, false);
        }

        private Vector3 VelocityOf(JoltPrim prim)
        {
            Vector3 v = Vector3.Zero;
            RunSync(scene => v = prim.Velocity);
            return v;
        }

        // ---- the air ----

        /// <summary>
        /// The wind alone pushes nothing (it has no face to push through) and drag alone is still air: neither moves a falling cube sideways; the two together carry it downwind.
        /// </summary>
        [TestCase(FluidBits.AirWind, false)]
        [TestCase(FluidBits.AirDrag, false)]
        [TestCase(FluidBits.AirWind | FluidBits.AirDrag, true)]
        public void TheWindPushesThroughTheDragAndNotWithoutIt(int bits, bool blown)
        {
            SetWind(10f, 0f);
            JoltPrim cube = AddShapedPrim(PrimitiveBaseShape.CreateBox(), new Vector3(100f, 100f, Ground + 300f), new Vector3(1f, 1f, 1f), true, Dense(20f));
            Only(cube, bits);
            WaitFor(cube);
            Seconds(2f);

            float drift = PositionOf(cube).X - 100f;
            TestContext.Out.WriteLine("bits " + bits + ": downwind drift " + drift + " m in 2 s");
            if (blown) Assert.That(drift, Is.GreaterThan(3f));
            else Assert.That(Math.Abs(drift), Is.LessThan(0.05f));
        }

        /// <summary>Drag alone: the falling cube settles at its terminal speed in still air; with every air bit off it keeps falling (Jolt's damping only).</summary>
        [TestCase(FluidBits.AirDrag, true)]
        [TestCase(NoBits, false)]
        public void AirDragAloneSetsATerminalSpeed(int bits, bool terminal)
        {
            JoltPrim cube = AddShapedPrim(PrimitiveBaseShape.CreateBox(), new Vector3(100f, 100f, Ground + 600f), new Vector3(1f, 1f, 1f), true, Dense(20f));
            Only(cube, bits);
            WaitFor(cube);
            Seconds(8f);

            float speed = -VerticalSpeed(cube);
            TestContext.Out.WriteLine("bits " + bits + ": " + speed + " m/s");
            if (terminal) Assert.That(speed, Is.EqualTo(17f).Within(2.5f));
            else Assert.That(speed, Is.GreaterThan(50f));
        }

        /// <summary>Jolt's own damping applies exactly while the air's drag bit is off, whatever else is on.</summary>
        [TestCase(FluidBits.AirDrag, false)]
        [TestCase(FluidBits.AirDrag | FluidBits.AirWind | FluidBits.LiquidDrag, false)]
        [TestCase(FluidBits.AirBuoyancy, true)]
        [TestCase(FluidBits.AirMagnus | FluidBits.LiquidDrag | FluidBits.LiquidBuoyancy, true)]
        [TestCase(NoBits, true)]
        public void JoltsDampingAppliesExactlyWhenTheAirDragIsOff(int bits, bool joltsDamping)
        {
            JoltPrim cube = AddShapedPrim(PrimitiveBaseShape.CreateBox(), new Vector3(100f, 100f, Ground + 100f), new Vector3(1f, 1f, 1f), true, Dense(600f));
            Only(cube, bits);
            WaitFor(cube);
            Seconds(0.2f);

            Assert.That(cube.DampingIsJolts, Is.EqualTo(joltsDamping));
        }

        /// <summary>Air buoyancy alone floats the balloon (a gravity factor near 0) with no drag and Jolt's damping; with every air bit off the same body falls at full weight.</summary>
        [TestCase(FluidBits.AirBuoyancy, true)]
        [TestCase(NoBits, false)]
        public void AirBuoyancyAloneFloatsABalloon(int bits, bool floats)
        {
            JoltPrim balloon = AddShapedPrim(PrimitiveBaseShape.CreateBox(), new Vector3(120f, 100f, Ground + 60f), new Vector3(1f, 1f, 1f), true, Dense(1.2f));
            Only(balloon, bits);
            WaitFor(balloon);
            Seconds(0.3f);

            if (floats) Assert.That(balloon.CurrentGravityFactor, Is.LessThan(0.01f));
            else Assert.That(balloon.CurrentGravityFactor, Is.EqualTo(1f));
            Assert.That(balloon.DampingIsJolts, Is.True, "no air drag either way");
        }

        /// <summary>Magnus alone: the spun ball curves in still air with no drag at all; without the bit it goes straight.</summary>
        [TestCase(FluidBits.AirMagnus, true)]
        [TestCase(FluidBits.AirDrag, false)]
        public void MagnusAloneCurvesASpunBall(int bits, bool curves)
        {
            JoltPrim ball = AddPhysicalSphere(new Vector3(50f, 128f, Ground + 40f), 0.22f, Dense(40f));
            Only(ball, bits);
            WaitFor(ball);
            Seconds(0.1f);
            Vector3 start = PositionOf(ball);
            SetVelocities(ball, new Vector3(20f, 0f, 0f), new Vector3(0f, 0f, 30f));

            Seconds(1f);

            float curve = PositionOf(ball).Y - start.Y;
            TestContext.Out.WriteLine("bits " + bits + ": curve " + curve + " m");
            if (curves) Assert.That(curve, Is.GreaterThan(1.0f));
            else Assert.That(curve, Is.EqualTo(0f).Within(0.1f));
        }

        // ---- the liquid ----

        private JoltPrim DropIntoTheSea(float density, int bits)
        {
            JoltPrim cube = AddShapedPrim(PrimitiveBaseShape.CreateBox(), new Vector3(100f, 128f, SeaSurfaceHeight + 1f), new Vector3(1f, 1f, 1f), true, Dense(density));
            Only(cube, bits);
            WaitFor(cube);
            return cube;
        }

        /// <summary>
        /// Liquid drag alone (Jolt's own terms through its buoyancy call at a density of 0, and the faces'): a stone that is not buoyed sinks at a terminal speed of the water's drag; with every liquid bit off it
        /// falls freely. This is the bit that rides inside Jolt's buoyancy call: it is switched apart through the call's arguments, and the buoyancy is unchanged (see the next test).
        /// </summary>
        [TestCase(FluidBits.LiquidDrag, true)]
        [TestCase(NoBits, false)]
        public void LiquidDragAloneSinksAStoneAtTheWatersTerminalSpeed(int bits, bool dragged)
        {
            MakeASea();
            JoltPrim stone = DropIntoTheSea(1500f, bits);
            Seconds(1.2f);

            float speed = -VerticalSpeed(stone);
            TestContext.Out.WriteLine("bits " + bits + ": " + speed + " m/s at 1.2 s, z " + PositionOf(stone).Z);
            if (dragged) Assert.That(speed, Is.InRange(2f, 6.5f), "held at its terminal speed (about 5 m/s)");
            else Assert.That(speed, Is.GreaterThan(9f), "free fall");
        }

        /// <summary>Liquid buoyancy alone: a block of wood floats at its waterline (it bobs, nothing damps it); without the bit, and without the drag, it sinks.</summary>
        [Test]
        public void LiquidBuoyancyAloneFloatsABlockAndDragAloneDoesNot()
        {
            MakeASea();
            JoltPrim floater = AddShapedPrim(PrimitiveBaseShape.CreateBox(), new Vector3(100f, 128f, SeaSurfaceHeight + 0.5f), new Vector3(0.5f, 0.5f, 0.5f), true, Dense(600f));
            Only(floater, FluidBits.LiquidBuoyancy);
            JoltPrim sinker = AddShapedPrim(PrimitiveBaseShape.CreateBox(), new Vector3(140f, 128f, SeaSurfaceHeight + 0.5f), new Vector3(0.5f, 0.5f, 0.5f), true, Dense(600f));
            Only(sinker, FluidBits.LiquidDrag);
            WaitFor(floater, sinker);
            Seconds(2f);

            // nothing damps it, so it bobs about its waterline for as long as it is watched: it is the mean over a few seconds that is the waterline
            float sum = 0f, lowest = float.MaxValue;
            const int samples = 40;
            for (int i = 0; i < samples; i++)
            {
                Seconds(0.1f);
                sum += Submerged(floater, 0.5f);
                lowest = Math.Min(lowest, PositionOf(floater).Z);
            }

            Assert.That(sum / samples, Is.EqualTo(600f / 1025f).Within(0.2f), "it floats about its waterline");
            Assert.That(lowest, Is.GreaterThan(SeaSurfaceHeight - 2f), "and never sinks");
            Assert.That(PositionOf(sinker).Z, Is.LessThan(SeaSurfaceHeight - 5f), "drag does not buoy it: it sinks");
        }

        /// <summary>
        /// The current alone carries nothing (it has no drag to carry through) and neither does buoyancy or drag in still water; the current and the drag together carry a block that is not buoyed.
        /// </summary>
        [TestCase(FluidBits.LiquidCurrent, false)]
        [TestCase(FluidBits.LiquidDrag, false)]
        [TestCase(FluidBits.LiquidCurrent | FluidBits.LiquidBuoyancy, false)]
        [TestCase(FluidBits.LiquidCurrent | FluidBits.LiquidDrag, true)]
        public void TheCurrentCarriesThroughTheDragAndNotWithoutIt(int bits, bool carried)
        {
            MakeASea(0.5f);
            JoltPrim cube = DropIntoTheSea(600f, bits);
            Seconds(1.2f);

            float vx = VelocityOf(cube).X;
            TestContext.Out.WriteLine("bits " + bits + ": sideways speed " + vx + " m/s");
            if (carried) Assert.That(vx, Is.GreaterThan(0.1f), "carried by the current");
            else Assert.That(Math.Abs(vx), Is.LessThan(0.02f));
        }

        /// <summary>The whole liquid group on and the air group off: a block floats and is carried as ever (the sea does not depend on the air's bits).</summary>
        [Test]
        public void TheLiquidBitsWorkWithEveryAirBitOff()
        {
            MakeASea(0.5f);
            JoltPrim box = AddShapedPrim(PrimitiveBaseShape.CreateBox(), new Vector3(100f, 128f, SeaSurfaceHeight + 0.5f), new Vector3(0.5f, 0.5f, 0.5f), true, Dense(600f));
            box.SetFluidModel(FluidBits.Air, false);
            WaitFor(box);
            Seconds(8f);
            Vector3 start = PositionOf(box);
            Seconds(10f);

            Assert.That(Submerged(box, 0.5f), Is.EqualTo(600f / 1025f).Within(0.05f), "it floats at its waterline");
            Assert.That(PositionOf(box).X - start.X, Is.GreaterThan(1.5f), "and the current carries it");
        }

        /// <summary>Every liquid bit off, the body is not buoyed, not dragged and not carried: a wooden block falls through the sea as through nothing.</summary>
        [Test]
        public void WithEveryLiquidBitOffABlockOfWoodSinksLikeAStone()
        {
            MakeASea(0.5f);
            JoltPrim box = AddShapedPrim(PrimitiveBaseShape.CreateBox(), new Vector3(100f, 128f, SeaSurfaceHeight + 0.5f), new Vector3(0.5f, 0.5f, 0.5f), true, Dense(600f));
            box.SetFluidModel(FluidBits.Liquid, false);
            WaitFor(box);
            Seconds(3f);

            Assert.That(PositionOf(box).Z, Is.LessThan(SeaSurfaceHeight - 8f), "on the sea bed");
            Assert.That(PositionOf(box).X, Is.EqualTo(100f).Within(0.5f), "and not carried");
        }
    }
}

using System;
using System.IO;
using Halcyon.Framework;
using LibreMetaverse;
using NUnit.Framework;
using ProtoBuf;

namespace Halcyon.Physics.Tests
{
    /// <summary>
    /// Brief 79c stage 4 (ADR physics/0007 item 6): the per-object controls of the air and the sea. Each has a default that an absent stored field gives, a range, and an effect a test measures;
    /// all the air bits off take the body out of the air but not out of the sea.
    /// </summary>
    public partial class JoltPrimTests
    {
        private JoltPrim FallingCube(float density, float height = 300f)
        {
            JoltPrim cube = AddShapedPrim(PrimitiveBaseShape.CreateBox(), new Vector3(100f, 100f, Ground + height), new Vector3(1f, 1f, 1f), true, Dense(density));
            WaitFor(cube);
            return cube;
        }

        // ---- the defaults, the ranges, the stored fields ----

        [Test]
        public void EveryControlHasItsDefault()
        {
            JoltPrim box = AddPhysicalBox(new Vector3(100f, 100f, Ground + 5f), new Vector3(1f, 1f, 1f));
            WaitFor(box);

            Assert.That(box.GetFluidModel(FluidBits.Defined), Is.True, "every bit is on");
            Assert.That(box.AirPressureScale, Is.EqualTo(1f));
            Assert.That(box.AirSkinFrictionScale, Is.EqualTo(1f));
            Assert.That(box.LiquidDragScale, Is.EqualTo(1f));
            Assert.That(box.RollingResistanceOverride, Is.Null);
        }

        [Test]
        public void TheControlsTakeTheirValuesWithinTheirRanges()
        {
            JoltPrim box = AddPhysicalBox(new Vector3(100f, 100f, Ground + 5f), new Vector3(1f, 1f, 1f));
            WaitFor(box);

            box.AirPressureScale = 2.5f;
            box.AirSkinFrictionScale = 1000f;      // above the range: held to it
            box.LiquidDragScale = 0f;
            box.RollingResistanceOverride = 7f;    // above the range: held to 1
            box.SetFluidModel(FluidBits.AirWind | FluidBits.AirMagnus, false);
            WaitFor(box);

            Assert.That(box.AirPressureScale, Is.EqualTo(2.5f));
            Assert.That(box.AirSkinFrictionScale, Is.EqualTo(100f));
            Assert.That(box.LiquidDragScale, Is.EqualTo(0f));
            Assert.That(box.RollingResistanceOverride, Is.EqualTo(1f));
            Assert.That(box.GetFluidModel(FluidBits.AirWind), Is.False);
            Assert.That(box.GetFluidModel(FluidBits.AirMagnus), Is.False);
            Assert.That(box.GetFluidModel(FluidBits.AirDrag), Is.True, "the bits that were not named are as they were");

            // a negative value gives the override up (HAL_DEFAULT is -1); a value that is not a number changes nothing
            box.AirPressureScale = -1f;
            box.LiquidDragScale = float.NaN;
            box.RollingResistanceOverride = -1f;
            WaitFor(box);
            Assert.That(box.AirPressureScale, Is.EqualTo(1f));
            Assert.That(box.LiquidDragScale, Is.EqualTo(0f));
            Assert.That(box.RollingResistanceOverride, Is.Null);
        }

        [Test]
        public void TheControlsAreStoredAndRestored()
        {
            JoltPrim box = AddPhysicalBox(new Vector3(100f, 100f, Ground + 5f), new Vector3(1f, 1f, 1f));
            box.SetFluidModel(FluidBits.AirWind | FluidBits.AirMagnus, false);
            box.AirPressureScale = 3f;
            box.AirSkinFrictionScale = 0.5f;
            box.LiquidDragScale = 4f;
            box.RollingResistanceOverride = 0.01f;
            WaitFor(box);

            PhysicsProperties restored = PhysicsProperties.DeserializeOrCreateNew(Material.WOOD, box.GetSerializedPhysicsProperties());

            Assert.That(restored.FluidOff, Is.EqualTo(FluidBits.AirWind | FluidBits.AirMagnus), "what is stored is the bits switched off");
            Assert.That(restored.AirPressureScale, Is.EqualTo(3f));
            Assert.That(restored.AirSkinFrictionScale, Is.EqualTo(0.5f));
            Assert.That(restored.LiquidDragScale, Is.EqualTo(4f));
            Assert.That(restored.RollingResistance, Is.EqualTo(0.01f));
        }

        /// <summary>Stored data from before these fields reads as the defaults: an absent field means the default, whatever the type's own default is.</summary>
        [Test]
        public void StoredDataWithoutTheFieldsReadsAsTheDefaults()
        {
            PhysicsProperties old = new PhysicsProperties { Buoyancy = 0.5f, Material = Material.STONE };
            byte[] bytes;
            using (MemoryStream ms = new MemoryStream())
            {
                Serializer.Serialize(ms, old);
                bytes = ms.ToArray();
            }

            PhysicsProperties read = PhysicsProperties.DeserializeOrCreateNew(Material.WOOD, bytes);

            Assert.That(read.Buoyancy, Is.EqualTo(0.5f));
            Assert.That(read.FluidOff, Is.Null);
            Assert.That(read.AirPressureScale, Is.Null);
            Assert.That(read.AirSkinFrictionScale, Is.Null);
            Assert.That(read.LiquidDragScale, Is.Null);
            Assert.That(read.RollingResistance, Is.Null);
            Assert.That(bytes.Length, Is.EqualTo(SerializedLength(new PhysicsProperties { Buoyancy = 0.5f, Material = Material.STONE })), "and a body that sets none of them writes no byte for them");
        }

        /// <summary>
        /// What is stored is the bits switched off, so a bit a later release adds is on for an object stored before it existed: stored with the wind off, read by code that defines one more bit (here 128), the
        /// extra bit is on and the wind is still off. A mask of the bits switched on would have had the new bit off.
        /// </summary>
        [Test]
        public void ABitAddedLaterIsOnForAnObjectStoredBeforeIt()
        {
            const int ExtraBit = 128;
            PhysicsProperties old = new PhysicsProperties { Material = Material.STONE, FluidOff = FluidBits.AirWind };
            byte[] bytes;
            using (MemoryStream ms = new MemoryStream())
            {
                Serializer.Serialize(ms, old);
                bytes = ms.ToArray();
            }

            PhysicsProperties read = PhysicsProperties.DeserializeOrCreateNew(Material.WOOD, bytes);
            int on = FluidBits.OnBits(read.FluidOff, FluidBits.Defined | ExtraBit);

            Assert.That(on & ExtraBit, Is.EqualTo(ExtraBit), "the new bit is on");
            Assert.That(on & FluidBits.AirWind, Is.EqualTo(0), "the wind is still off");
            Assert.That(on, Is.EqualTo((FluidBits.Defined | ExtraBit) & ~FluidBits.AirWind));
            Assert.That(FluidBits.OnBits(null, FluidBits.Defined | ExtraBit), Is.EqualTo(FluidBits.Defined | ExtraBit), "and an object that never set anything has every bit on, the new one too");
        }

        /// <summary>Named bits only: a set leaves the others, a bit that is not defined is ignored, and switching everything back on stores nothing.</summary>
        [Test]
        public void ASetChangesOnlyTheNamedBitsAndStoresOnlyTheBitsSwitchedOff()
        {
            JoltPrim box = AddPhysicalBox(new Vector3(100f, 100f, Ground + 5f), new Vector3(1f, 1f, 1f));
            WaitFor(box);

            box.SetFluidModel(FluidBits.AirDrag | FluidBits.LiquidDrag, false);
            box.SetFluidModel(FluidBits.LiquidDrag, true);
            box.SetFluidModel(128, false);
            box.SetFluidModel(0, false);
            WaitFor(box);

            Assert.That(box.GetFluidModel(FluidBits.AirDrag), Is.False);
            Assert.That(box.GetFluidModel(FluidBits.LiquidDrag), Is.True);
            Assert.That(box.GetFluidModel(FluidBits.AirDrag | FluidBits.LiquidDrag), Is.False, "every named bit must be on");
            Assert.That(box.GetFluidModel(FluidBits.AirWind | FluidBits.Liquid), Is.True);
            Assert.That(box.GetFluidModel(128), Is.False, "a bit that is not defined is never on");
            Assert.That(box.GetFluidModel(0), Is.False, "none named");
            Assert.That(PhysicsProperties.DeserializeOrCreateNew(Material.WOOD, box.GetSerializedPhysicsProperties()).FluidOff, Is.EqualTo(FluidBits.AirDrag));

            box.SetFluidModel(FluidBits.AirDrag, true);
            WaitFor(box);
            Assert.That(PhysicsProperties.DeserializeOrCreateNew(Material.WOOD, box.GetSerializedPhysicsProperties()).FluidOff, Is.Null, "nothing switched off: nothing stored");
        }

        private static int SerializedLength(PhysicsProperties p)
        {
            using (MemoryStream ms = new MemoryStream())
            {
                Serializer.Serialize(ms, p);
                return (int)ms.Length;
            }
        }

        /// <summary>
        /// A region of the previous minor reads data written with these fields: a reader that does not know the numbers ignores them (ADR 0047). The reader here is a contract with only the members that existed
        /// (1 to 31): it reads the buoyancy and the material and nothing fails.
        /// </summary>
        [Test]
        public void AReaderThatDoesNotKnowTheFieldsIgnoresThem()
        {
            PhysicsProperties written = new PhysicsProperties { Buoyancy = 0.25f, Material = Material.METAL, FluidOff = FluidBits.AirWind | FluidBits.LiquidDrag, AirPressureScale = 2f, AirSkinFrictionScale = 3f, LiquidDragScale = 5f, RollingResistance = 0.2f };
            byte[] bytes;
            using (MemoryStream ms = new MemoryStream())
            {
                Serializer.Serialize(ms, written);
                bytes = ms.ToArray();
            }

            using (MemoryStream ms = new MemoryStream(bytes))
            {
                PreviousMinorReader read = Serializer.Deserialize<PreviousMinorReader>(ms);
                Assert.That(read.Buoyancy, Is.EqualTo(0.25f));
                Assert.That(read.Material.Density, Is.EqualTo(Material.METAL.Density));
            }
        }

        [ProtoContract]
        private class PreviousMinorReader
        {
            [ProtoMember(7)]
            public float Buoyancy { get; set; }

            [ProtoMember(8)]
            public Material Material { get; set; }
        }

        // ---- feels the wind ----

        /// <summary>
        /// Off, the body is out of the air: no wind, no drag, no air buoyancy, and Jolt's own damping again: a sheet falls straight in a gale and a balloon of density 1.2 falls (it has nothing to float it).
        /// </summary>
        [Test]
        public void ABodyThatDoesNotFeelTheWindIsOutOfTheAirModelAndKeepsJoltsDamping()
        {
            SetWind(15f, 0f);
            JoltPrim sheet = AddBox(new Vector3(100f, 100f, Ground + 60f), new Vector3(1f, 1f, 0.01f), JoltScene.AddPrimShapeFlags.Physical, Dense(600f));
            JoltPrim balloon = AddShapedPrim(PrimitiveBaseShape.CreateBox(), new Vector3(120f, 100f, Ground + 60f), new Vector3(1f, 1f, 1f), true, Dense(1.2f));
            WaitFor(sheet, balloon);
            sheet.SetFluidModel(FluidBits.Air, false);
            balloon.SetFluidModel(FluidBits.Air, false);
            WaitFor(sheet, balloon);
            Seconds(3f);

            Assert.That(PositionOf(sheet).X, Is.EqualTo(100f).Within(0.01f), "the gale does not blow it");
            Assert.That(balloon.CurrentGravityFactor, Is.EqualTo(1f), "the air does not float the balloon");
            Assert.That(PositionOf(balloon).Z, Is.LessThan(Ground + 60f - 30f), "it falls, with only Jolt's damping to slow it");
            Assert.That(PositionOf(balloon).X, Is.EqualTo(120f).Within(0.01f));
            Assert.That(sheet.DampingIsJolts, Is.True);
        }

        /// <summary>Back on, it is in the air again: the gravity factor and the damping are the model's.</summary>
        [Test]
        public void ABodyThatFeelsTheWindAgainIsBackInTheModel()
        {
            JoltPrim balloon = AddShapedPrim(PrimitiveBaseShape.CreateBox(), new Vector3(120f, 100f, Ground + 60f), new Vector3(1f, 1f, 1f), true, Dense(1.2f));
            balloon.SetFluidModel(FluidBits.Air, false);
            WaitFor(balloon);
            Seconds(0.2f);
            Assert.That(balloon.CurrentGravityFactor, Is.EqualTo(1f));

            balloon.SetFluidModel(FluidBits.Air, true);
            WaitFor(balloon);
            Seconds(0.2f);

            Assert.That(balloon.CurrentGravityFactor, Is.LessThan(0.01f), "1 - 1.2 / 1.2 about 0 at this height, 0.99 of it at 60 m");
            Assert.That(balloon.DampingIsJolts, Is.False);
        }

        /// <summary>It is out of the air, not out of the sea: an opted-out block of wood still floats.</summary>
        [Test]
        public void ABodyThatDoesNotFeelTheWindStillFloats()
        {
            MakeASea();
            JoltPrim box = AddShapedPrim(PrimitiveBaseShape.CreateBox(), new Vector3(100f, 128f, SeaSurfaceHeight + 0.5f), new Vector3(0.5f, 0.5f, 0.5f), true, Dense(600f));
            box.SetFluidModel(FluidBits.Air, false);
            WaitFor(box);
            Seconds(10f);

            float submerged = Submerged(box, 0.5f);
            Assert.That(submerged, Is.EqualTo(600f / 1025f).Within(0.05f), "it floats at its waterline");
        }

        // ---- the coefficients ----

        /// <summary>The terminal speed goes as 1 / sqrt(Cp): twice the pressure coefficient, 0.707 of the speed.</summary>
        [Test]
        public void TwiceThePressureCoefficientFallsAtOneOverRootTwoOfTheSpeed()
        {
            float[] speed = new float[2];
            float[] scales = { 1f, 2f };
            for (int k = 0; k < 2; k++)
            {
                if (k > 0) RecreateScene();
                JoltPrim cube = FallingCube(20f);
                cube.AirPressureScale = scales[k];
                WaitFor(cube);
                Seconds(10f);
                speed[k] = -VerticalSpeed(cube);
            }

            TestContext.Out.WriteLine("terminal speed " + speed[0] + " at Cp x1, " + speed[1] + " at x2");
            Assert.That(speed[1] / speed[0], Is.EqualTo(1f / (float)Math.Sqrt(2f)).Within(0.03f));
        }

        /// <summary>No pressure coefficient, no drag on a face moving into the air: the cube falls on past what it would settle at (skin friction only on its sides).</summary>
        [Test]
        public void NoPressureCoefficientLeavesAFallingCubeNoTerminalSpeedToSpeakOf()
        {
            JoltPrim cube = FallingCube(20f, 600f);
            cube.AirPressureScale = 0f;
            WaitFor(cube);
            Seconds(10f);

            Assert.That(-VerticalSpeed(cube), Is.GreaterThan(60f), "past the 17 m/s of its terminal speed, and still gaining");
        }

        /// <summary>
        /// Skin friction acts along a face: a sheet sliding edge-first through still air at 20 m/s in a world without gravity is slowed by it alone, a hundred times the default's slows it a hundred times as much.
        /// </summary>
        [Test]
        public void TheSkinFrictionScaleSlowsASlidingSheet()
        {
            float[] lost = new float[2];
            float[] scales = { 1f, 100f };
            for (int k = 0; k < 2; k++)
            {
                RecreateWeightless();
                JoltPrim sheet = AddBox(new Vector3(100f, 100f, Ground + 60f), new Vector3(1f, 1f, 0.01f), JoltScene.AddPrimShapeFlags.Physical, Dense(600f));
                sheet.AirSkinFrictionScale = scales[k];
                WaitFor(sheet);
                SetVelocities(sheet, new Vector3(20f, 0f, 0f), Vector3.Zero);
                Seconds(1f);
                Vector3 v = Vector3.Zero;
                RunSync(scene => v = sheet.Velocity);
                lost[k] = 20f - v.X;
            }

            TestContext.Out.WriteLine("speed lost in a second: " + lost[0] + " at Cf x1, " + lost[1] + " at x100");
            Assert.That(lost[0], Is.GreaterThan(0.1f));
            Assert.That(lost[1] / lost[0], Is.GreaterThan(10f), "far more");
        }

        /// <summary>Magnus off: the spun ball goes straight.</summary>
        [Test]
        public void ASpunBallWithMagnusOffGoesStraight()
        {
            JoltPrim ball = AddPhysicalSphere(new Vector3(50f, 128f, Ground + 40f), 0.22f, Dense(40f));
            ball.SetFluidModel(FluidBits.AirMagnus, false);
            WaitFor(ball);
            Seconds(0.1f);
            Vector3 start = PositionOf(ball);
            SetVelocities(ball, new Vector3(20f, 0f, 0f), new Vector3(0f, 0f, 30f));

            Seconds(1f);

            Assert.That(PositionOf(ball).Y - start.Y, Is.EqualTo(0f).Within(0.1f), "it does not curve (2 m with Magnus on)");
        }

        // ---- the sea ----

        /// <summary>
        /// Water drag of 0 leaves a floating block in a current where it is (nothing couples it to the water: the faces' drag and Jolt's two terms are both scaled), and of 1 a current of 0.5 m/s carries it.
        /// </summary>
        [TestCase(0f, false)]
        [TestCase(1f, true)]
        public void TheLiquidDragScaleSetsHowFarTheCurrentCarriesABlock(float scale, bool moves)
        {
            MakeASea(0.5f);
            JoltPrim box = AddShapedPrim(PrimitiveBaseShape.CreateBox(), new Vector3(100f, 128f, SeaSurfaceHeight + 0.5f), new Vector3(0.5f, 0.5f, 0.5f), true, Dense(600f));
            box.LiquidDragScale = scale;
            WaitFor(box);
            Seconds(8f);
            Vector3 start = PositionOf(box);
            Seconds(10f);

            float drift = PositionOf(box).X - start.X;
            TestContext.Out.WriteLine("water drag x" + scale + ": drift " + drift + " m in 10 s");
            if (moves) Assert.That(drift, Is.GreaterThan(1.5f));
            else Assert.That(Math.Abs(drift), Is.LessThan(0.3f));
        }

        // ---- rolling ----

        /// <summary>
        /// A rolling resistance of the body's own takes the pair's place: a wooden ball on a floor of flesh (C_rr 0.05) with 0.005 of its own rolls as far as wood on wood does.
        /// </summary>
        [Test]
        public void ARollingResistanceOfTheBodiesOwnReplacesThePairs()
        {
            AddRollingFloor();
            JoltPrim ball = AddPhysicalSphere(new Vector3(105f, 150f, Ground + 1f + 0.1f + 0.002f), 0.2f, Material.WOOD);
            ball.RollingResistanceOverride = 0.005f;
            WaitFor(ball);
            Seconds(0.5f);
            Vector3 start = PositionOf(ball);

            const float v0 = 1f;
            SetVelocities(ball, new Vector3(v0, 0f, 0f), new Vector3(0f, v0 / 0.1f, 0f));
            RollUntilStopped(ball, 60f);

            float expected = RollingDistance(0.4f, v0, 0.005f, 0f, 0f);
            Assert.That(PositionOf(ball).X - start.X, Is.EqualTo(expected).Within(expected * 0.08f), "a tenth of the pair's resistance, ten times the distance");
        }

        // ---- the sleep rule and the controls ----

        /// <summary>The pressure coefficient scales the wind's push that the sleep rule weighs: a light box held at 8 m/s is woken when its coefficient is multiplied by ten.</summary>
        [Test]
        public void ThePressureCoefficientIsInTheSleepRulesPush()
        {
            JoltPrim box = RestingBox(50f);
            Seconds(4f);
            SetWind(8f, 0f);
            Seconds(1f);
            Assert.That(IsAsleep(box), Is.True, "held at 8 m/s");

            box.AirPressureScale = 10f;
            WaitFor(box);
            Seconds(2.5f);

            Assert.That(IsAsleep(box), Is.False);
        }

        /// <summary>A body that does not feel the wind is never woken by it.</summary>
        [Test]
        public void ABodyThatDoesNotFeelTheWindIsNotWokenByAGale()
        {
            JoltPrim box = RestingBox(50f);
            box.SetFluidModel(FluidBits.Air, false);
            WaitFor(box);
            Seconds(4f);
            Assert.That(IsAsleep(box), Is.True);

            SetWind(30f, 0f);
            Seconds(3f);

            Assert.That(IsAsleep(box), Is.True);
        }
    }
}

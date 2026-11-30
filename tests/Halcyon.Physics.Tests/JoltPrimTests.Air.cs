using System;
using System.Diagnostics;
using System.Linq;
using Halcyon.Framework;
using Halcyon.Physics.Manager.Vehicle;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Physics.Tests
{
    /// <summary>
    /// Brief 79a stage 4 (ADR physics/0007 item 3), in the scene the simulator runs: the face model's drag and lift against the handbook (spike S4), air buoyancy as the gravity factor, Jolt's damping
    /// off under the model, vehicles and scripted buoyancy out of it where the ADR says, the Magnus force of a spun ball and the cost.
    /// </summary>
    public partial class JoltPrimTests
    {
        private static Material Dense(float density)
        {
            return new Material(Material.WOOD.StaticFriction, Material.WOOD.DynamicFriction, 0.3f, density);
        }

        private float VerticalSpeed(JoltPrim prim)
        {
            float v = 0f;
            RunSync(scene => v = prim.Velocity.Z);
            return v;
        }

        // ---- drag against the handbook: a body falls at the speed where 1/2 rho Cd A v^2 = m g (1 - rho / rho_body) ----

        /// <summary>
        /// A cube of a cubic metre and 20 kg falls face-on at the speed the handbook's Cd of 1.05 gives (17.5 m/s, 17.0 with its air's buoyancy); the model has a flat plate's 1.17 for every face, so
        /// it settles a little under (spike S4: 5.8% for the stone cube).
        /// </summary>
        [Test]
        public void ALightCubeFallsAtTheHandbooksTerminalSpeed()
        {
            JoltPrim cube = AddShapedPrim(PrimitiveBaseShape.CreateBox(), new Vector3(100f, 100f, Ground + 300f), new Vector3(1f, 1f, 1f), true, Dense(20f));
            WaitFor(cube);
            Seconds(10f);

            float handbook = (float)Math.Sqrt(2f * 20f * 9.8f * (1f - 1.2f / 20f) / (1.2f * 1.05f * 1f));
            float speed = -VerticalSpeed(cube);
            TestContext.Out.WriteLine("cube terminal " + speed + " against the handbook's " + handbook);
            Assert.That(speed, Is.EqualTo(handbook).Within(0.10f * handbook));
            Assert.That(speed, Is.LessThan(handbook * 1.02f), "the plate's 1.17 is above the cube's 1.05");
        }

        /// <summary>A ball of 0.5 m and density 50 (26 kg) falls at the speed the handbook's sphere Cd of 0.47 gives (about 34 m/s), within 10%: its hull is a coarse one of at most 48 faces (spike S4: 4.6% under).</summary>
        [Test]
        public void ASphereFallsAtTheHandbooksTerminalSpeedOnItsHull()
        {
            JoltPrim ball = AddPhysicalSphere(new Vector3(100f, 100f, Ground + 900f), 0.5f, Dense(50f));
            Seconds(18f);

            float handbook = (float)Math.Sqrt(2f * ball.Mass * 9.8f * (1f - 1.2f / 50f) / (1.2f * 0.47f * (float)Math.PI * 0.25f * 0.25f));
            float speed = -VerticalSpeed(ball);
            TestContext.Out.WriteLine("sphere terminal " + speed + " against the handbook's " + handbook + " (mass " + ball.Mass + ", faces " + ball.AirFaceCount + ")");
            Assert.That(ball.AirFaceCount, Is.LessThanOrEqualTo(AirFaceBuilder.MaxFacesPerBody));
            Assert.That(speed, Is.EqualTo(handbook).Within(0.10f * handbook));
        }

        /// <summary>A sheet of wood (1 x 1 x 0.01 m, 6 kg) falls flat at about 9.1 m/s, a flat plate's 1.17 (spike S4).</summary>
        [Test]
        public void AWoodSheetFallsFlatAtAboutNinePointOneMetresASecond()
        {
            JoltPrim sheet = AddShapedPrim(PrimitiveBaseShape.CreateBox(), new Vector3(100f, 100f, Ground + 200f), new Vector3(1f, 1f, 0.01f), true, Dense(600f));
            WaitFor(sheet);
            Seconds(7f);

            float speed = -VerticalSpeed(sheet);
            Assert.That(speed, Is.EqualTo(9.1f).Within(0.12f * 9.1f));
        }

        /// <summary>A sheet tilted 10 degrees glides: it travels sideways as it falls (lift from the pressure on its face), where a cube falls straight.</summary>
        [Test]
        public void ATiltedSheetGlides()
        {
            Quaternion tilt = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 10f * Utils.DEG_TO_RAD);
            JoltPrim sheet = AddBox(new Vector3(100f, 100f, Ground + 200f), new Vector3(1f, 1f, 0.01f), JoltScene.AddPrimShapeFlags.Physical, Dense(600f), tilt);
            WaitFor(sheet);
            Vector3 start = PositionOf(sheet);
            Seconds(6f);

            Vector3 now = PositionOf(sheet);
            TestContext.Out.WriteLine("tilted sheet: fell " + (start.Z - now.Z) + " m, moved " + new System.Numerics.Vector2(now.X - start.X, now.Y - start.Y).Length() + " m sideways");
            Assert.That(new System.Numerics.Vector2(now.X - start.X, now.Y - start.Y).Length(), Is.GreaterThan(3f), "it glides");
            Assert.That(float.IsFinite(now.X) && float.IsFinite(now.Z), Is.True);
        }

        /// <summary>A sheet of a gram (0.25 x 0.25 x 0.002 m, density 8) stays finite and glides: the solver guards hold.</summary>
        [Test]
        public void AGramSheetStaysFinite()
        {
            Quaternion tilt = Quaternion.CreateFromAxisAngle(Vector3.UnitX, 20f * Utils.DEG_TO_RAD);
            JoltPrim sheet = AddBox(new Vector3(100f, 100f, Ground + 60f), new Vector3(0.25f, 0.25f, 0.002f), JoltScene.AddPrimShapeFlags.Physical, Dense(8f), tilt);
            WaitFor(sheet);

            for (int i = 0; i < 20; i++)
            {
                Seconds(1f);
                Vector3 p = PositionOf(sheet), v = Vector3.Zero, w = Vector3.Zero;
                RunSync(scene => { v = sheet.Velocity; w = sheet.AngularVelocity; });
                Assert.That(float.IsFinite(p.X) && float.IsFinite(p.Y) && float.IsFinite(p.Z), Is.True, "position at " + i);
                Assert.That(v.Length(), Is.LessThan(40f), "speed at " + i);
                Assert.That(w.Length(), Is.LessThanOrEqualTo(100.5f), "spin at " + i);
            }
        }

        // ---- the air's buoyancy as the gravity factor ----

        /// <summary>The gravity factor is the weight trim less rho_air V / m: 1 - rho_air / density, at the air's density of the cube's height above the region's water.</summary>
        [TestCase(1f)]
        [TestCase(600f)]
        [TestCase(7850f)]
        public void AirBuoyancyIsTheGravityFactor(float density)
        {
            float expected = 1f - Atmosphere.AirDensity(100f) / density;   // the cube is 100 m above the water
            JoltPrim cube = AddShapedPrim(PrimitiveBaseShape.CreateBox(), new Vector3(100f, 100f, Ground + 100f), new Vector3(1f, 1f, 1f), true, Dense(density));
            WaitFor(cube);
            Seconds(0.2f);

            Assert.That(cube.CurrentGravityFactor, Is.EqualTo(expected).Within(0.003f), "density " + density);
            Assert.That(cube.DisplacedVolume, Is.EqualTo(1f).Within(0.01f));
        }

        /// <summary>The weight trim is the factor's first term; buoyancy does not scale with it (ADR item 2): a trim of 0.5 on a wooden cube is 0.5 less the air's.</summary>
        [Test]
        public void TheTrimAndTheAirsBuoyancyAreSeparateTerms()
        {
            JoltPrim cube = AddShapedPrim(PrimitiveBaseShape.CreateBox(), new Vector3(100f, 100f, Ground + 100f), new Vector3(1f, 1f, 1f), true, Dense(600f));
            cube.SetMaterial(GravityTrim(0.5f), false, Halcyon.Physics.Manager.MaterialChanges.GravityMultiplier);
            WaitFor(cube);
            Seconds(0.2f);

            Assert.That(cube.CurrentGravityFactor, Is.EqualTo(0.5f - Atmosphere.AirDensity(100f) / 600f).Within(0.003f));
        }

        /// <summary>A body of 1 kg a cubic metre (density 1) is neutral where the air's density is 1.0 (2064 m): below it rises, above it sinks.</summary>
        [TestCase(1000f, true)]
        [TestCase(3000f, false)]
        public void ABodyOfDensityOneFindsItsHeight(float height, bool rises)
        {
            JoltPrim cube = AddShapedPrim(PrimitiveBaseShape.CreateBox(), new Vector3(100f, 100f, Ground + height), new Vector3(1f, 1f, 1f), true, Dense(1f));
            WaitFor(cube);
            Seconds(3f);

            float vz = VerticalSpeed(cube);
            if (rises) Assert.That(vz, Is.GreaterThan(0.5f), "rises at 1000 m");
            else Assert.That(vz, Is.LessThan(-0.1f), "sinks at 3000 m");
        }

        /// <summary>Sea level is the region's water height: the same cube at the same z feels the air of that height above the water.</summary>
        [Test]
        public void SeaLevelIsTheRegionsWaterHeight()
        {
            m_scene.RegionSettings.WaterHeight = 1000.0;
            JoltPrim cube = AddShapedPrim(PrimitiveBaseShape.CreateBox(), new Vector3(100f, 100f, 1060f), new Vector3(1f, 1f, 1f), true, Dense(1f));
            WaitFor(cube);
            Seconds(0.2f);

            Assert.That(cube.CurrentGravityFactor, Is.EqualTo(1f - 1.2f).Within(0.02f), "air of sea level there, 1.2 kg/m^3: not the 1.11 of a thousand metres up");
        }

        /// <summary>
        /// A body of density 0.1 (a helium balloon: 0.1 kg a cubic metre) is finite and stable under the model: it rises and settles at the speed where the drag balances its buoyancy
        /// (about 4 m/s for a cubic metre), with no NaN and no runaway. The minimum density goes below 1 on this evidence.
        /// </summary>
        [Test]
        public void ABodyOfDensityPointOneIsFiniteAndStable()
        {
            JoltPrim balloon = AddShapedPrim(PrimitiveBaseShape.CreateBox(), new Vector3(100f, 100f, Ground + 5f), new Vector3(1f, 1f, 1f), true, Dense(0.1f));
            WaitFor(balloon);

            for (int i = 0; i < 8; i++)
            {
                Seconds(1f);
                Vector3 p = PositionOf(balloon), v = Vector3.Zero, w = Vector3.Zero;
                RunSync(scene => { v = balloon.Velocity; w = balloon.AngularVelocity; });
                Assert.That(float.IsFinite(p.Z) && float.IsFinite(v.Z) && float.IsFinite(w.X), Is.True, "second " + i);
                Assert.That(v.Length(), Is.LessThan(15f), "speed at " + i);
            }

            Assert.That(VerticalSpeed(balloon), Is.EqualTo(3.9f).Within(1.2f), "terminal: 1/2 rho Cp A v^2 = (rho - 0.1) g V");
        }

        // ---- Jolt's damping is off under the model; vehicles and scripted buoyancy stay out of it ----

        /// <summary>A dense body thrown sideways at 10 m/s loses only its drag (0.2% in 5 s for a 20-tonne cube), where Jolt's damping of 0.02 a second would take 10%.</summary>
        [Test]
        public void JoltsDampingIsOffUnderTheModel()
        {
            JoltPrim cube = AddShapedPrim(PrimitiveBaseShape.CreateBox(), new Vector3(100f, 100f, Ground + 500f), new Vector3(1f, 1f, 1f), true, Dense(20000f));
            WaitFor(cube);
            Seconds(0.2f);
            SetVelocities(cube, new Vector3(10f, 0f, 0f), Vector3.Zero);

            Seconds(5f);

            float vx = 0f;
            RunSync(scene => vx = cube.Velocity.X);
            Assert.That(vx, Is.GreaterThan(9.9f), "drag alone: 0.0036 m/s^2");
            Assert.That(vx, Is.LessThan(10f));
        }

        /// <summary>A vehicle is exempt from the model (decision 8): not under it, with Jolt's damping and gravity factor 1 whatever its density, and when it is a vehicle no more it is under the model again.</summary>
        [Test]
        public void AVehicleIsOutOfTheModelAndComesBack()
        {
            JoltPrim car = AddShapedPrim(PrimitiveBaseShape.CreateBox(), new Vector3(100f, 100f, Ground + 100f), new Vector3(1f, 1f, 1f), true, Dense(1f));
            WaitFor(car);
            Seconds(0.2f);
            Assert.That(car.UnderAirModel, Is.True, "a plain body");
            Assert.That(car.CurrentGravityFactor, Is.LessThan(0f), "buoyant");

            car.SetVehicleType(VehicleType.Car);
            WaitFor(car);
            Seconds(0.2f);

            Assert.That(car.IsVehicle, Is.True);
            Assert.That(car.UnderAirModel, Is.False);
            Assert.That(car.CurrentGravityFactor, Is.EqualTo(1f), "no physical buoyancy");

            car.SetVehicleType(VehicleType.None);
            WaitFor(car);
            Seconds(0.2f);

            Assert.That(car.UnderAirModel, Is.True, "VEHICLE_TYPE_NONE leaves a plain body");
            Assert.That(car.CurrentGravityFactor, Is.LessThan(0f));
        }

        /// <summary>A scripted buoyancy is the object's whole buoyancy (reading f): llSetBuoyancy(1.0) hangs a body of any density, no physical buoyancy on top of it; drag still acts.</summary>
        [Test]
        public void AScriptedBuoyancyOverridesThePhysicalOneButDragStillActs()
        {
            JoltPrim cube = AddShapedPrim(PrimitiveBaseShape.CreateBox(), new Vector3(100f, 100f, Ground + 300f), new Vector3(1f, 1f, 1f), true, Dense(600f));
            cube.Buoyancy = 1.0f;
            WaitFor(cube);
            SetVelocities(cube, new Vector3(20f, 0f, 0f), Vector3.Zero);

            Seconds(3f);

            Vector3 v = Vector3.Zero;
            RunSync(scene => v = cube.Velocity);
            Assert.That(Math.Abs(v.Z), Is.LessThan(0.1f), "it hangs");
            Assert.That(cube.CurrentGravityFactor, Is.EqualTo(0f));
            Assert.That(v.X, Is.LessThan(19.5f).And.GreaterThan(17f), "and the air slows it: 1/2 rho Cp A v^2 / m = 0.48 m/s^2 at 20 m/s");
        }

        // ---- Magnus ----

        /// <summary>
        /// A ball 0.22 m across of density 40 thrown at 20 m/s with a spin of 30 rad/s about the vertical curves about 2 m in a second (spike S4: 1.99 m; a point mass with the handbook drag and the same
        /// lift law 2.24); with none it goes straight, and the other way round it curves the other way.
        /// </summary>
        [TestCase(0f, 0f, 0.1f)]
        [TestCase(30f, 2.0f, 0.5f)]
        [TestCase(-30f, -2.0f, 0.5f)]
        public void ASpunBallCurves(float spin, float sideways, float tolerance)
        {
            JoltPrim ball = AddPhysicalSphere(new Vector3(50f, 128f, Ground + 40f), 0.22f, Dense(40f));
            Seconds(0.1f);
            Vector3 start = PositionOf(ball);
            SetVelocities(ball, new Vector3(20f, 0f, 0f), new Vector3(0f, 0f, spin));

            Seconds(1f);

            float y = PositionOf(ball).Y - start.Y;
            TestContext.Out.WriteLine("spin " + spin + ": " + y + " m sideways");
            Assert.That(y, Is.EqualTo(sideways).Within(tolerance));
        }

        // ---- the arrow ----

        /// <summary>
        /// An arrow (a 0.7 m shaft, a heavy point and two fins at the tail, 56 g, its centre of mass 0.11 m ahead of the middle) launched at 40 m/s with its axis 30 degrees off its velocity turns point-first: about 10 degrees off from 0.3 s on, pointing
        /// along its flight at the best (spike S4: under 3 degrees in 0.45 s, then 2 to 8).
        /// </summary>
        [Test]
        public void AnArrowTurnsPointFirst()
        {
            Vector3 at = new Vector3(60f, 128f, Ground + 40f);
            Quaternion rot = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 30f * Utils.DEG_TO_RAD);
            JoltPrim shaft = AddBox(at, new Vector3(0.7f, 0.008f, 0.008f), JoltScene.AddPrimShapeFlags.Physical, Material.WOOD, rot);
            Vector3 tipOffset = new Vector3(0.3575f, 0f, 0f), finOffset = new Vector3(-0.3f, 0f, 0f);
            JoltPrim tip = AddBox(at + tipOffset * rot, new Vector3(0.02f, 0.012f, 0.012f), JoltScene.AddPrimShapeFlags.Physical, Material.METAL, rot);
            JoltPrim finY = AddBox(at + finOffset * rot, new Vector3(0.1f, 0.05f, 0.001f), JoltScene.AddPrimShapeFlags.Physical, Material.WOOD, rot);
            JoltPrim finZ = AddBox(at + finOffset * rot, new Vector3(0.1f, 0.001f, 0.05f), JoltScene.AddPrimShapeFlags.Physical, Material.WOOD, rot);
            tip.LinkToNewParent(shaft, tipOffset, Quaternion.Identity);
            WaitForLink(shaft, tip);
            finY.LinkToNewParent(shaft, finOffset, Quaternion.Identity);
            WaitForLink(shaft, finY);
            finZ.LinkToNewParent(shaft, finOffset, Quaternion.Identity);
            WaitForLink(shaft, finZ);
            Seconds(0.05f);

            SetVelocities(shaft, new Vector3(40f, 0f, 0f), Vector3.Zero);
            float sum = 0f, smallest = 180f, largest = 0f;
            int samples = 0;
            for (int k = 1; k <= 12; k++)
            {
                Seconds(0.06f);
                Quaternion q = Quaternion.Identity;
                Vector3 v = Vector3.Zero;
                RunSync(scene => { q = shaft.Rotation; v = shaft.Velocity; });
                Vector3 axis = Vector3.UnitX * q;
                float angle = (float)Math.Acos(Math.Clamp((axis.X * v.X + axis.Y * v.Y + axis.Z * v.Z) / v.Length(), -1f, 1f)) * Utils.RAD_TO_DEG;
                if (k >= 5)   // from 0.3 s: it has turned and weathercocks about the line of flight, as a point-heavy arrow does (spike S4: 2 to 8 degrees)
                {
                    sum += angle;
                    samples++;
                    smallest = Math.Min(smallest, angle);
                    largest = Math.Max(largest, angle);
                }
            }

            TestContext.Out.WriteLine("arrow: from 0.3 s to 0.72 s " + sum / samples + " degrees off its velocity on average, " + smallest + " to " + largest + ", mass " + shaft.Mass + ", faces " + shaft.AirFaceCount);
            Assert.That(shaft.AirFaceCount, Is.LessThanOrEqualTo(AirFaceBuilder.MaxFacesPerBody));
            Assert.That(sum / samples, Is.LessThan(12f), "turned from 30 degrees to about 10");
            Assert.That(smallest, Is.LessThan(5f), "and it points along its flight");
            Assert.That(largest, Is.LessThan(25f), "never back to where it began");
        }

        // ---- the cost ----

        /// <summary>
        /// 1000 boxes falling at once, every one under the model with its 6 faces. The cost bound of the next test is a measurement of the machine as much as of the code (it failed on a loaded one, and a Debug
        /// build runs ten times slower than the Release the spike measured), so what this test holds is the work, which does not depend on either: every one of the 1000 bodies has its 6 faces (so a step's
        /// model work is 6000 face evaluations, bounded by <see cref="AirFaceBuilder.MaxFacesPerBody"/> a body), is under the model and is falling, and the 200 steps ran as 200 steps.
        /// </summary>
        [Test]
        public void ThousandFallingBoxesAreEachModelledWithSixFacesInEveryStep()
        {
            JoltPrim[] boxes = FallingBoxes();

            Step(20);
            int before = m_scene.StepSerial;
            Step(200);

            Assert.That(m_scene.StepSerial - before, Is.EqualTo(200), "200 frames are 200 steps of the world");
            Assert.That(boxes.Sum(b => b.AirFaceCount), Is.EqualTo(6000), "six faces a box, a thousand boxes: the model's work in a step");
            Assert.That(boxes.Max(b => b.AirFaceCount), Is.LessThanOrEqualTo(AirFaceBuilder.MaxFacesPerBody));
            Assert.That(boxes.Count(b => b.Velocity.Z < -1f), Is.EqualTo(1000), "all of them are falling, from 5000 m, under the model");
        }

        /// <summary>
        /// What a step costs with 1000 falling boxes (spike S4: Jolt 0.35 ms and the model 1.7 us a box; measured here with a timer round the model: 1.8 us a box, so 1.8 ms a step for 1000, the rest is Jolt
        /// and the prims' sync); a benchmark, so explicit: it is a wall-clock bound and says as much about the machine it ran on (run it on a quiet one, in Release). The test above holds the work.
        /// </summary>
        [Test, Explicit("a wall-clock benchmark: run it on a quiet machine, in Release")]
        public void ThousandFallingBoxesCostLessThanAStepsBudget()
        {
            FallingBoxes();

            Step(20);
            Stopwatch watch = Stopwatch.StartNew();
            Step(200);
            watch.Stop();

            double perStep = watch.Elapsed.TotalMilliseconds / 200;
            TestContext.Out.WriteLine("1000 falling boxes: " + perStep.ToString("F2") + " ms a step in all (Jolt, the model, the prims' sync)");
            Assert.That(perStep, Is.LessThan(8.0));
        }

        private JoltPrim[] FallingBoxes()
        {
            JoltPrim[] boxes = new JoltPrim[1000];
            for (int i = 0; i < boxes.Length; i++)
            {
                Vector3 at = new Vector3(10f + 7f * (i % 32), 10f + 7f * (i / 32), 5000f);
                boxes[i] = AddBox(at, new Vector3(0.5f, 0.5f, 0.5f), JoltScene.AddPrimShapeFlags.Physical, Dense(600f));
            }
            return boxes;
        }
    }
}

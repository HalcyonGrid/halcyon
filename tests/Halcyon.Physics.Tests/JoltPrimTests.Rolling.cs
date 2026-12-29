using System;
using Halcyon.Framework;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Physics.Tests
{
    /// <summary>
    /// ADR physics/0007 item 5: the spin limit of 100 rad/s at one collision step, and rolling resistance, a torque of C_rr N r against a round body's rolling.
    /// Under it a rolling body stops in (1 + I / (m r^2)) v^2 / (2 C_rr g): 1.4 times v^2 / (2 C_rr g) for a solid ball, 5/3 for a thin shell.
    /// </summary>
    public partial class JoltPrimTests
    {
        private void SetVelocities(JoltPrim prim, Vector3 velocity, Vector3 spin)
        {
            RunSync(scene => prim.SetInitialVelocities(velocity, spin));
        }

        private Vector3 SpinOf(JoltPrim prim)
        {
            Vector3 spin = Vector3.Zero;
            RunSync(scene => spin = prim.AngularVelocity);
            return spin;
        }

        /// <summary>Second Life's limit was 62.8 rad/s, Halcyon's 28 (the old PhysX plugin's): it is 100 now, at one collision step, which a ball of 0.05 m rolls to 5 m/s under.</summary>
        [Test]
        public void ABallSpinsAt90RadiansASecondWithoutBeingHeldTo28()
        {
            RecreateWeightless();
            JoltPrim ball = AddPhysicalSphere(new Vector3(100f, 100f, Ground + 50f), 0.1f, Material.WOOD);
            Step(2);

            SetVelocities(ball, Vector3.Zero, new Vector3(0f, 90f, 0f));
            Seconds(0.2f);

            Assert.That(SpinOf(ball).Length(), Is.GreaterThan(85f), "kept (the damping of 0.05 a second costs 1 in 100 over 0.2 s)");
        }

        [Test]
        public void ASpinAboveTheLimitIsHeldToIt()
        {
            RecreateWeightless();
            JoltPrim ball = AddPhysicalSphere(new Vector3(100f, 100f, Ground + 50f), 0.1f, Material.WOOD);
            Step(2);

            SetVelocities(ball, Vector3.Zero, new Vector3(0f, 250f, 0f));
            Seconds(0.1f);

            Assert.That(SpinOf(ball).Length(), Is.EqualTo(100f).Within(1f), "the engine's limit, 100 rad/s");
        }

        /// <summary>
        /// A ball rolls without slip at its limit and loses nothing to the floor but its rolling resistance: a 0.05 m ball of metal on a long steel slab, sent at 5 m/s at 100 rad/s, keeps its speed over a
        /// tenth of a second (S2: no slip below the limit, v / r = 100).
        /// </summary>
        [Test]
        public void ABallRollsAtTheLimitWithoutSlip()
        {
            AddBox(new Vector3(150f, 150f, Ground + 0.5f), new Vector3(100f, 10f, 1f), JoltScene.AddPrimShapeFlags.FromSceneStartup, Material.METAL);
            JoltPrim ball = AddPhysicalSphere(new Vector3(110f, 150f, Ground + 1f + 0.05f + 0.002f), 0.1f, Material.METAL);
            Seconds(0.3f);

            SetVelocities(ball, new Vector3(5f, 0f, 0f), new Vector3(0f, 100f, 0f));
            Seconds(0.15f);

            Vector3 v = ball.Velocity;
            Vector3 w = SpinOf(ball);
            Assert.That(v.X, Is.EqualTo(5f).Within(0.15f), "the speed is kept");
            Assert.That(w.Y, Is.EqualTo(100f).Within(3f), "and the spin");
            Assert.That(v.X - w.Y * 0.05f, Is.EqualTo(0f).Within(0.3f), "with no slip: v - w r");
        }

        /// <summary>
        /// A floor of the soft kind (flesh, C_rr 0.05) 100 m long: the region's terrain is a height field whose triangle edges slow a small fast ball (spike S2: a pre-existing finding, not the
        /// rolling resistance's), so the distances are measured on a slab of a prim.
        /// </summary>
        private void AddRollingFloor()
        {
            AddBox(new Vector3(150f, 150f, Ground + 0.5f), new Vector3(100f, 10f, 1f), JoltScene.AddPrimShapeFlags.FromSceneStartup, Material.FLESH);
        }

        /// <summary>
        /// How far a ball rolls with a rolling resistance and, if any, damping: v' = -(C g + b v) / (1 + k), b = damping_linear + damping_angular k, k = I / (m r^2). Without damping (b = 0) it is the
        /// textbook (1 + k) v^2 / (2 C g). Jolt's default damping (0.02 and 0.05 a second) is off for a body under the air model.
        /// </summary>
        private static float RollingDistance(float k, float v0, float resistance, float linearDamping, float angularDamping)
        {
            float cg = resistance * 9.8f;
            float b = linearDamping + angularDamping * k;
            if (b <= 0f) return (1f + k) * v0 * v0 / (2f * cg);
            return (1f + k) / (b * b) * (b * v0 - cg * (float)Math.Log(1f + b * v0 / cg));
        }

        /// <summary>
        /// A ball sent rolling stops in (1 + I / (m r^2)) v^2 / (2 C_rr g), C_rr the larger of its own and the surface's (wood 0.005, flesh 0.05): a solid wooden ball of 0.2 m at 3 m/s on flesh stops in
        /// 1.4 x 9 / (2 x 0.05 x 9.8) = 12.9 metres (Jolt's damping is off under the air model; with it, the distance would be 11.08).
        /// </summary>
        [Test]
        public void ASolidBallRollsToAStopInOnePointFourTimesTheTextbookDistance()
        {
            AddRollingFloor();
            JoltPrim ball = AddPhysicalSphere(new Vector3(105f, 150f, Ground + 1f + 0.1f + 0.002f), 0.2f, Material.WOOD);
            Seconds(0.5f);
            Vector3 start = PositionOf(ball);

            const float v0 = 3f;
            SetVelocities(ball, new Vector3(v0, 0f, 0f), new Vector3(0f, v0 / 0.1f, 0f));
            RollUntilStopped(ball, 30f);

            float expected = RollingDistance(0.4f, v0, 0.05f, 0f, 0f);
            Assert.That(expected, Is.EqualTo(12.857f).Within(0.01f), "1.4 x 9 / (2 x 0.05 x 9.8)");
            Assert.That(PositionOf(ball).X - start.X, Is.EqualTo(expected).Within(expected * 0.05f));
        }

        /// <summary>The same ball on a floor that resists less (wood on wood, 0.005) rolls ten times as far: C_rr is the pair's.</summary>
        [Test]
        public void ABallOnAFloorThatResistsLessRollsFarther()
        {
            AddBox(new Vector3(150f, 150f, Ground + 0.5f), new Vector3(100f, 10f, 1f), JoltScene.AddPrimShapeFlags.FromSceneStartup, Material.WOOD);
            JoltPrim ball = AddPhysicalSphere(new Vector3(105f, 150f, Ground + 1f + 0.1f + 0.002f), 0.2f, Material.WOOD);
            Seconds(0.5f);
            Vector3 start = PositionOf(ball);

            const float v0 = 1f;
            SetVelocities(ball, new Vector3(v0, 0f, 0f), new Vector3(0f, v0 / 0.1f, 0f));
            RollUntilStopped(ball, 60f);

            float expected = RollingDistance(0.4f, v0, 0.005f, 0f, 0f);
            Assert.That(PositionOf(ball).X - start.X, Is.EqualTo(expected).Within(expected * 0.08f));
        }

        /// <summary>
        /// The torque is C_rr N r for the time of a step, and never more than the spin there is about the axes the body rolls on: a body stops rolling, it does not roll back. The inertia matters only for
        /// that bound, so a hollow ball (its shell's inertia, measured in <c>AHollowBallHasTheInertiaOfAShell</c>) has the same torque and the (1 + I / (m r^2)) of its rolling is larger by the inertia.
        /// (A hollow ball's own rolling cannot be measured on the engine's hulls: a hollowed sphere is a compound of hulls, and a coarse faceted hull loses more to its facets than to the resistance.)
        /// </summary>
        [TestCase(0.05f, 10f, 0.1f, 0.015f, 0.004f, 100f, 0.00075f)]
        [TestCase(0.05f, 10f, 0.1f, 0.015f, 0.0004f, 1f, 0.0004f)]
        public void TheRollingImpulseIsTheTorqueOfAStepAndNoMoreThanTheSpin(float resistance, float normalForce, float reach, float step, float inertia, float rate, float expected)
        {
            Assert.That(JoltPrim.RollingImpulse(resistance, normalForce, reach, step, inertia, rate), Is.EqualTo(expected).Within(1e-6f));
        }

        /// <summary>C_rr belongs to the pair: a ball of metal on a slab of metal (0.0012, hardened steel on steel) at 0.5 m/s rolls 1.4 x 0.25 / (2 x 0.0012 x 9.8) = 14.9 m, far past the wooden one's metre.</summary>
        [Test]
        public void AMetalBallOnMetalRollsFarBecauseItsPairResistsLess()
        {
            AddBox(new Vector3(150f, 150f, Ground + 0.5f), new Vector3(100f, 10f, 1f), JoltScene.AddPrimShapeFlags.FromSceneStartup, Material.METAL);
            JoltPrim ball = AddPhysicalSphere(new Vector3(105f, 150f, Ground + 1f + 0.1f + 0.002f), 0.2f, Material.METAL);
            Seconds(0.5f);
            Vector3 start = PositionOf(ball);

            const float v0 = 0.5f;
            SetVelocities(ball, new Vector3(v0, 0f, 0f), new Vector3(0f, v0 / 0.1f, 0f));
            RollUntilStopped(ball, 60f);

            float expected = RollingDistance(0.4f, v0, 0.0012f, 0f, 0f);
            Assert.That(PositionOf(ball).X - start.X, Is.EqualTo(expected).Within(expected * 0.1f));
        }

        /// <summary>The pair's C_rr is the larger of the two sides' values: metal on metal 0.0012 (hardened steel on steel), wood on the terrain 0.05, a rubber tyre on stone 0.012; a custom material has wood's.</summary>
        [Test]
        public void TheRollingResistanceOfAPairIsTheLargerOfTheTwo()
        {
            Assert.That(Material.CombineRollingResistance(Material.METAL, Material.METAL), Is.EqualTo(0.0012f));
            Assert.That(Material.CombineRollingResistance(Material.WOOD, Material.GROUND), Is.EqualTo(0.05f));
            Assert.That(Material.CombineRollingResistance(Material.RUBBER, Material.STONE), Is.EqualTo(0.012f));
            Assert.That(Material.CombineRollingResistance(Material.GLASS, Material.LIGHT), Is.EqualTo(0.001f));
            Assert.That(Material.CombineRollingResistance(new Material(0.5f, 0.4f, 0.5f, 700f), Material.METAL), Is.EqualTo(0.005f));
            Assert.That(Material.FLESH.RollingResistance, Is.EqualTo(0.05f));
            Assert.That(Material.PLASTIC.RollingResistance, Is.EqualTo(0.005f));
        }

        private void RollUntilStopped(JoltPrim ball, float maxSeconds)
        {
            int still = 0;
            for (float t = 0f; t < maxSeconds && still < 20; t += 0.1f)
            {
                Seconds(0.1f);
                float speed = 0f;
                RunSync(scene => speed = ball.Velocity.Length());
                still = speed < 0.01f ? still + 1 : 0;
            }
        }

        /// <summary>
        /// What presses a ball on the ground under water is its weight less the water's it displaces, all of it or the part of the ball that is under the surface, so the resistance is a share of that:
        /// on a floor of flesh (C_rr 0.05) a ball of 1150 kg/m^3 rolls 1.4 v^2 / (2 C_rr g (1 - s 1025 / 1150)), s the part submerged. The liquid's drag is off, which would stop it much sooner.
        /// </summary>
        [TestCase(1f, 0.7f)]
        [TestCase(0.5f, 1.5f)]
        [TestCase(0f, 1.5f)]
        public void ABallInTheSeaIsHeldBackByTheWeightItPressesWith(float submerged, float v0)
        {
            const float radius = 0.1f, density = 1150f;
            float floor = Ground + 1f;
            m_scene.RegionSettings.WaterHeight = submerged == 1f ? floor + 10f : submerged == 0.5f ? floor + radius : floor - 0.5f;
            AddRollingFloor();
            JoltPrim ball = AddPhysicalSphere(new Vector3(105f, 150f, floor + radius + 0.002f), 2f * radius, Dense(density));
            ball.SetFluidModel(FluidBits.LiquidDrag | FluidBits.AirDrag | FluidBits.AirWind, false);
            WaitFor(ball);
            Seconds(1.5f);
            Vector3 start = PositionOf(ball);

            // Jolt's own damping stands in for the air's drag while that is off: 0.02 and 0.05 a second, the share of a rolling ball's speed RollingDistance takes
            SetVelocities(ball, new Vector3(v0, 0f, 0f), new Vector3(0f, v0 / radius, 0f));
            RollUntilStopped(ball, 60f);

            float expected = RollingDistance(0.4f, v0, 0.05f * (1f - submerged * 1025f / density), 0.02f, 0.05f);
            TestContext.Out.WriteLine("rolled " + (PositionOf(ball).X - start.X) + " m of " + expected);
            Assert.That(PositionOf(ball).X - start.X, Is.EqualTo(expected).Within(expected * 0.05f));
        }

        /// <summary>A ball lighter than the water it is in presses on nothing it touches: rolling, and pushed against the floor at every step, it spins as one whose rolling resistance is 0 does.</summary>
        [Test]
        public void ABallTheSeaLiftsHasNoRollingResistance()
        {
            const float radius = 0.1f;
            float floor = Ground + 1f;
            m_scene.RegionSettings.WaterHeight = floor + 10f;
            AddRollingFloor();
            JoltPrim ball = AddPhysicalSphere(new Vector3(105f, 150f, floor + radius), 2f * radius, Dense(100f));
            JoltPrim free = AddPhysicalSphere(new Vector3(105f, 152f, floor + radius), 2f * radius, Dense(100f));
            free.RollingResistanceOverride = 0f;
            foreach (JoltPrim each in new[] { ball, free })
            {
                each.SetFluidModel(FluidBits.LiquidDrag, false);
                WaitFor(each);
            }

            for (int i = 0; i < 10; i++)
            {
                foreach (JoltPrim each in new[] { ball, free }) SetVelocities(each, new Vector3(0.05f, 0f, -0.5f), new Vector3(0f, 0.5f, 0f));
                Step(1);
                Assert.That(SpinOf(ball).Length(), Is.EqualTo(SpinOf(free).Length()).Within(1e-3f), "step " + i);
            }
        }

        /// <summary>A cube is not round: no rolling resistance acts on it, and a spinning cube on the ground is slowed by its friction alone, as before.</summary>
        [Test]
        public void ACubeHasNoRollingResistance()
        {
            AddBox(new Vector3(150f, 150f, Ground + 0.5f), new Vector3(100f, 10f, 1f), JoltScene.AddPrimShapeFlags.FromSceneStartup, Material.METAL);
            JoltPrim cube = AddPhysicalBox(new Vector3(110f, 150f, Ground + 1f + 0.1f + 0.002f), new Vector3(0.2f, 0.2f, 0.2f), Material.METAL);
            Seconds(0.5f);
            Vector3 start = PositionOf(cube);

            // sliding at 0.5 m/s: metal on metal, dynamic friction 0.42: v^2 / (2 x 0.42 x g) = 0.03 m; with a rolling resistance of 0.0012 added it would not change by 1 mm
            SetVelocities(cube, new Vector3(0.5f, 0f, 0f), Vector3.Zero);
            Seconds(2f);

            Assert.That(PositionOf(cube).X - start.X, Is.EqualTo(0.25f / (2f * 0.42f * 9.8f)).Within(0.01f));
        }
    }
}

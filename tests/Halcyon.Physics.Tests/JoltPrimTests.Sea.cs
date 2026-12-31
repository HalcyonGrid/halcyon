using System;
using Halcyon.Framework;
using Halcyon.Physics.Manager;
using Halcyon.Physics.Manager.Vehicle;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Physics.Tests
{
    /// <summary>
    /// ADR physics/0007 item 4, spike S5: the sea. A region's water is salt water of 1025 kg/m^3 to its water height; a body that touches it floats by Jolt's buoyancy fed with
    /// rho_sea V_displacing / m (the volume that has mass), with Jolt's drag and the face model's both, drifts with the current, and does not sleep while it settles. Nothing but the current moves the water.
    /// The sea's surface here is 10 m above the 20 m ground.
    /// </summary>
    public partial class JoltPrimTests
    {
        private const float SeaSurfaceHeight = Ground + 10f;

        private void MakeASea(float current = 0f)
        {
            m_scene.RegionSettings.WaterHeight = SeaSurfaceHeight;
            if (current != 0f)
            {
                Vector2[] cells = new Vector2[256];
                for (int i = 0; i < cells.Length; i++) cells[i] = new Vector2(current, 0f);
                m_scene.RegionWaterCurrents = cells;
            }
        }

        /// <summary>The fraction of a box's height that is under the sea surface.</summary>
        private float Submerged(JoltPrim prim, float height)
        {
            return (SeaSurfaceHeight - (PositionOf(prim).Z - height / 2f)) / height;
        }

        // ---- the fluid as data ----

        [Test]
        public void TheRegionsSeaIsSaltWaterToItsWaterHeight()
        {
            MakeASea();
            Fluid sea = m_scene.Sea;

            Assert.That(sea.Density, Is.EqualTo(1025f));
            Assert.That(sea.Viscosity, Is.EqualTo(1.08e-3f));
            Assert.That(sea.SurfacePoint.Z, Is.EqualTo(SeaSurfaceHeight));
            Assert.That(sea.SurfaceNormal, Is.EqualTo(System.Numerics.Vector3.UnitZ));
            Assert.That(sea.Contains(new System.Numerics.Vector3(100f, 100f, SeaSurfaceHeight - 0.1f)), Is.True);
            Assert.That(sea.Contains(new System.Numerics.Vector3(100f, 100f, SeaSurfaceHeight + 0.1f)), Is.False);
        }

        /// <summary>The velocity is the bilinear interpolation of the four cells, as the vehicles' currents read them.</summary>
        [Test]
        public void TheSeasVelocityIsTheCurrentsInterpolation()
        {
            Vector2[] cells = new Vector2[256];
            cells[3 * 16 + 5] = new Vector2(1f, 0f);   // x cell 5, y cell 3: the corner (80, 48)
            cells[3 * 16 + 6] = new Vector2(3f, 2f);
            cells[4 * 16 + 5] = new Vector2(1f, 4f);
            cells[4 * 16 + 6] = new Vector2(3f, 6f);
            Fluid sea = Fluid.Seawater(SeaSurfaceHeight, cells);

            Assert.That(sea.VelocityAt(new System.Numerics.Vector3(80f, 48f, 0f)).X, Is.EqualTo(1f).Within(1e-5f), "on the cell's corner");
            System.Numerics.Vector3 middle = sea.VelocityAt(new System.Numerics.Vector3(88f, 56f, 0f));
            Assert.That(middle.X, Is.EqualTo(2f).Within(1e-5f), "the middle of the four");
            Assert.That(middle.Y, Is.EqualTo(3f).Within(1e-5f));
            Assert.That(Fluid.Seawater(SeaSurfaceHeight, null).VelocityAt(new System.Numerics.Vector3(1f, 1f, 1f)), Is.EqualTo(System.Numerics.Vector3.Zero), "still without a field");
        }

        /// <summary>
        /// A block on the shore, half in the sea, stays asleep while the current's largest push on it is less than what holds it, and what presses it on the ground is its weight less the water's it
        /// displaces: that of the half that is under the surface. A 0.5 m block of 1200 kg/m^3 weighs 1470 N and presses with 842; with 214, what the water of the whole block would leave, a current of
        /// 1.3 m/s (253 N at most) would wake it at every look.
        /// </summary>
        [Test]
        public void ABlockHalfInTheSeaSleepsUnderTheWeightTheSeaLeavesIt()
        {
            MakeASea(1.3f);
            m_scene.RegionSettings.WaterHeight = Ground + 0.25;
            JoltPrim block = AddShapedPrim(PrimitiveBaseShape.CreateBox(), new Vector3(128f, 128f, Ground + 0.25f), new Vector3(0.5f, 0.5f, 0.5f), true, Dense(1200f));
            WaitFor(block);
            Seconds(10f);

            int awake = 0;
            for (int i = 0; i < 400; i++)
            {
                Step(1);
                bool sleeping = false;
                RunSync(scene => sleeping = block.IsSleeping);
                if (!sleeping) awake++;
            }

            Assert.That(awake, Is.Zero, "awake for " + awake + " of 400 steps");
        }

        /// <summary>A block that lies on the sea's floor in a current too weak to move it falls asleep, wherever it lies and whatever part of it is under the surface.</summary>
        [TestCase(0.35f)]
        [TestCase(3f)]
        public void ABlockOnTheSeasFloorSleepsInACurrentThatDoesNotMoveIt(float depth)
        {
            MakeASea(0.3f);
            m_scene.RegionSettings.WaterHeight = Ground + depth;
            JoltPrim block = AddShapedPrim(PrimitiveBaseShape.CreateBox(), new Vector3(120.4f, 120.7f, Ground + 0.25f), new Vector3(0.5f, 0.5f, 0.5f), true, Dense(1200f));
            WaitFor(block);
            Seconds(10f);

            int awake = 0;
            for (int i = 0; i < 200; i++)
            {
                Step(1);
                if (!IsAsleep(block)) awake++;
            }

            Assert.That(awake, Is.Zero, "awake for " + awake + " of 200 steps");
        }

        // ---- floating and sinking ----

        /// <summary>
        /// Wood (600) floats about 59% under the sea (600 / 1025); plastic (1200), stone and a stone box hollowed to 0.5 sink: the displaced volume is the volume that has mass, so a hollow prim is a tube
        /// that floats or sinks by its material alone. A wooden box hollowed to 0.95 (one solid hull, its mass is the walls') floats as the solid one does, and so does a stone box hollowed to 0.95 not:
        /// it sinks (spike S5, with the walls' mass).
        /// </summary>
        [TestCase(600f, 0f, true)]
        [TestCase(1200f, 0f, false)]
        [TestCase(2700f, 0f, false)]
        [TestCase(600f, 0.5f, true)]
        [TestCase(2700f, 0.5f, false)]
        [TestCase(600f, 0.95f, true)]
        [TestCase(2700f, 0.95f, false)]
        public void ABodyFloatsOrSinksByItsMaterialAlone(float density, float hollow, bool floats)
        {
            MakeASea();
            PrimitiveBaseShape pbs = PrimitiveBaseShape.CreateBox();
            pbs.Hollow(hollow);
            JoltPrim box = AddShapedPrim(pbs, new Vector3(128f, 128f, SeaSurfaceHeight + 1f), new Vector3(0.5f, 0.5f, 0.5f), true, Dense(density));
            WaitFor(box);
            Seconds(20f);

            if (floats)
            {
                float submerged = Submerged(box, 0.5f);
                Assert.That(submerged, Is.EqualTo(density / 1025f).Within(0.05f), "wood floats " + (density / 1025f) + " under");
                Assert.That(PositionOf(box).Z, Is.GreaterThan(Ground + 2f), "and is not on the sea floor");
            }
            else
            {
                Assert.That(PositionOf(box).Z, Is.EqualTo(Ground + 0.25f).Within(0.05f), "on the sea floor");
            }
        }

        /// <summary>A block on a region border floats as one in the middle.</summary>
        [Test]
        public void ABlockOnTheBorderFloatsAsInTheMiddle()
        {
            MakeASea();
            JoltPrim box = AddShapedPrim(PrimitiveBaseShape.CreateBox(), new Vector3(255.8f, 128f, SeaSurfaceHeight + 1f), new Vector3(0.5f, 0.5f, 0.5f), true, Dense(600f));
            WaitFor(box);
            Seconds(20f);

            Assert.That(Submerged(box, 0.5f), Is.EqualTo(600f / 1025f).Within(0.05f));
        }

        /// <summary>
        /// A raft of 50 kg (2 x 2 x 0.1 m) with a box of 2 kg on it floats level with a draft of (50 + 2) / (1025 x 4) = 0.0127 m and keeps the box. It does not fall asleep above its waterline
        /// (spike S5's raft slept 3.6 mm high, a third of its draft).
        /// </summary>
        [Test]
        public void ARaftWithABoxOnItFloatsLevelAtItsDraft()
        {
            MakeASea();
            JoltPrim raft = AddShapedPrim(PrimitiveBaseShape.CreateBox(), new Vector3(128f, 128f, SeaSurfaceHeight + 0.2f), new Vector3(2f, 2f, 0.1f), true, Dense(125f));
            JoltPrim box = AddShapedPrim(PrimitiveBaseShape.CreateBox(), new Vector3(128.3f, 128f, SeaSurfaceHeight + 0.36f), new Vector3(0.2f, 0.2f, 0.2f), true, Dense(250f));
            WaitFor(raft, box);
            Seconds(20f);

            Vector3 r = PositionOf(raft), b = PositionOf(box);
            float draft = SeaSurfaceHeight - (r.Z - 0.05f);
            Quaternion q = Quaternion.Identity;
            RunSync(scene => q = raft.Rotation);
            float tilt = (float)Math.Acos(Math.Clamp((Vector3.UnitZ * q).Z, -1f, 1f)) * Utils.RAD_TO_DEG;
            TestContext.Out.WriteLine("raft draft " + draft + " (expected 0.0127), tilt " + tilt + ", box height over the raft " + (b.Z - r.Z));
            Assert.That(draft, Is.EqualTo(0.0127f).Within(0.0127f * 0.15f));
            Assert.That(tilt, Is.LessThan(2f));
            Assert.That(b.Z - r.Z, Is.EqualTo(0.15f).Within(0.02f), "the box stays on the raft");
        }

        /// <summary>
        /// A keel boat (a wooden hull 3 x 1 x 0.8 m with a metal keel 2 x 0.05 x 0.6 m under it, linked) rolled 30 degrees rights itself, drifts with a current of 0.5 m/s, and keeps less of a push
        /// sideways than of one along its length: the keel's faces resist the water (spike S5: 1.4 degrees left, 0.41 of the current, 0.21 against 0.53 of a push of 1 m/s after 2 s).
        /// </summary>
        [TestCase("none")]
        [TestCase("sideways")]
        [TestCase("along")]
        public void AKeelBoatRightsItselfDriftsWithTheCurrentAndResistsSideways(string push)
        {
            MakeASea(0.5f);
            Quaternion roll = Quaternion.CreateFromAxisAngle(Vector3.UnitX, 30f * Utils.DEG_TO_RAD);
            Vector3 at = new Vector3(128f, 128f, SeaSurfaceHeight + 0.2f);
            JoltPrim hull = AddBox(at, new Vector3(3f, 1f, 0.8f), JoltScene.AddPrimShapeFlags.Physical, Dense(600f), roll);
            JoltPrim keel = AddBox(at + new Vector3(0f, 0f, -0.7f) * roll, new Vector3(2f, 0.05f, 0.6f), JoltScene.AddPrimShapeFlags.Physical, Dense(7850f), roll);
            keel.LinkToNewParent(hull, new Vector3(0f, 0f, -0.7f), Quaternion.Identity);
            WaitForLink(hull, keel);
            Seconds(20f);

            Quaternion q = Quaternion.Identity;
            Vector3 v = Vector3.Zero;
            RunSync(scene => { q = hull.Rotation; v = hull.Velocity; });
            float rolled = (float)Math.Acos(Math.Clamp((Vector3.UnitZ * q).Z, -1f, 1f)) * Utils.RAD_TO_DEG;

            if (push == "none")
            {
                TestContext.Out.WriteLine("keel boat " + hull.Mass + " kg: rolled " + rolled + " degrees, velocity " + v);
                Assert.That(rolled, Is.LessThan(8f), "it rights itself from 30 degrees");
                Assert.That(v.X, Is.GreaterThan(0.5f * 0.3f).And.LessThan(0.5f * 1.05f), "and drifts with the current (S5: 0.41 of it after 20 s, here 0.93: the hull catches more of it than a lone hull did)");
                return;
            }

            Vector3 dir = push == "sideways" ? Vector3.UnitY : Vector3.UnitX;
            float before = Vector3.Dot(v, dir);
            hull.AddForce(dir * hull.Mass, ForceType.GlobalLinearImpulse);
            Seconds(2f);
            RunSync(scene => v = hull.Velocity);
            float kept = Vector3.Dot(v, dir) - (push == "along" ? before : 0f);
            TestContext.Out.WriteLine("keel boat pushed " + push + " by 1 m/s: " + kept + " of it left after 2 s");
            if (push == "sideways") Assert.That(kept, Is.LessThan(0.4f), "the keel resists (S5: 0.21)");
            else Assert.That(kept, Is.GreaterThan(0.35f), "along its length it keeps more (S5: 0.53)");
        }

        // ---- currents ----

        /// <summary>The current moves the bodies in the water: a floating block drifts at a good part of a current of 0.5 m/s in 20 s, and still water leaves it where it was.</summary>
        [TestCase(0.5f, true)]
        [TestCase(0f, false)]
        public void TheCurrentMovesAFloatingBody(float current, bool moves)
        {
            MakeASea(current);
            JoltPrim box = AddShapedPrim(PrimitiveBaseShape.CreateBox(), new Vector3(100f, 128f, SeaSurfaceHeight + 0.5f), new Vector3(0.5f, 0.5f, 0.5f), true, Dense(600f));
            WaitFor(box);
            Seconds(5f);
            Vector3 start = PositionOf(box);
            Seconds(20f);

            float drift = PositionOf(box).X - start.X;
            TestContext.Out.WriteLine("drift in 20 s " + drift + " m");
            if (moves) Assert.That(drift, Is.GreaterThan(3f), "the water carries it");
            else Assert.That(Math.Abs(drift), Is.LessThan(0.2f), "nothing but the current moves the water");
        }

        // ---- what is out of it ----

        /// <summary>Reading f: a scripted buoyancy is the whole buoyancy: llSetBuoyancy(1.0) hangs a stone block where it is in the water, 0.5 sinks a block of wood that would float; the water's drag still acts.</summary>
        [TestCase(1.0f, 2500f, true)]
        [TestCase(0.5f, 600f, false)]
        public void AScriptedBuoyancyActsOnItsOwnValueAloneInTheSea(float buoyancy, float density, bool hangs)
        {
            MakeASea();
            JoltPrim box = AddShapedPrim(PrimitiveBaseShape.CreateBox(), new Vector3(100f, 100f, SeaSurfaceHeight - 4f), new Vector3(0.5f, 0.5f, 0.5f), true, Dense(density));
            box.Buoyancy = buoyancy;
            WaitFor(box);
            float start = PositionOf(box).Z;

            Seconds(3f);

            float moved = PositionOf(box).Z - start;
            if (hangs) Assert.That(Math.Abs(moved), Is.LessThan(0.1f), "it hangs");
            else Assert.That(moved, Is.LessThan(-0.5f), "it sinks, though wood would float: no physical buoyancy on top of the scripted one");
        }

        /// <summary>Vehicles are exempt from every physical buoyancy (decision 8): a wooden car sinks to the floor of the sea (a boat's buoyancy is the script's, and the vehicle code holds a boat at the water).</summary>
        [Test]
        public void AVehicleHasNoPhysicalBuoyancy()
        {
            MakeASea();
            JoltPrim boat = AddShapedPrim(PrimitiveBaseShape.CreateBox(), new Vector3(100f, 100f, SeaSurfaceHeight + 0.5f), new Vector3(1f, 1f, 1f), true, Dense(600f));
            boat.SetVehicleType(VehicleType.Car);
            WaitFor(boat);
            Seconds(0.2f);
            Assert.That(boat.IsVehicle, Is.True);

            Seconds(15f);

            Assert.That(PositionOf(boat).Z, Is.LessThan(Ground + 2f), "it sank: " + PositionOf(boat));
        }

        /// <summary>
        /// A weight trim of 0 in the sea: the displaced water's weight against none of its own pushes the body up, whatever the trim (buoyancy does not scale with it, ADR item 2), and it rises. ADR
        /// physics/0007 item 2 says it then "rests on the surface with no draft (the buoyancy goes to nothing as it surfaces, so it is not thrown out)"; **it is not so**: it has the speed the water's drag
        /// allows when it reaches the surface and no weight to stop it, so it leaves the water and goes on up (about 4 m/s for a 0.5 m block of wood: 66 m above the surface after 25 s). Pinned as it
        /// is, finite and risen; reported to the owner (the progress file) rather than tuned.
        /// </summary>
        [Test]
        public void AWeightlessBodyRisesToTheSurface()
        {
            MakeASea();
            JoltPrim box = AddShapedPrim(PrimitiveBaseShape.CreateBox(), new Vector3(100f, 100f, SeaSurfaceHeight - 5f), new Vector3(0.5f, 0.5f, 0.5f), true, Dense(600f));
            box.SetMaterial(GravityTrim(0f), false, Halcyon.Physics.Manager.MaterialChanges.GravityMultiplier);
            WaitFor(box);
            Seconds(5f);

            Vector3 p = PositionOf(box), v = Vector3.Zero;
            RunSync(scene => v = box.Velocity);
            TestContext.Out.WriteLine("weightless block after 5 s: " + p + " velocity " + v);
            Assert.That(float.IsFinite(p.Z) && float.IsFinite(v.Z), Is.True);
            Assert.That(p.Z, Is.GreaterThan(SeaSurfaceHeight - 5f + 3f), "pushed up, the weight trim does not scale the sea's buoyancy");
            Assert.That(v.Z, Is.GreaterThan(0f), "rising");
        }

        /// <summary>A hollow box and a linkset displace the volume that has mass: the sum of the parts' hollowed volumes.</summary>
        [Test]
        public void ALinksetDisplacesTheSumOfItsPartsVolumes()
        {
            JoltPrim root = AddBox(new Vector3(100f, 100f, Ground + 40f), new Vector3(1f, 1f, 1f), JoltScene.AddPrimShapeFlags.Physical, Dense(600f));
            PrimitiveBaseShape hollow = PrimitiveBaseShape.CreateBox();
            hollow.Hollow(0.95f);
            JoltPrim child = AddShapedPrim(hollow, new Vector3(102f, 100f, Ground + 40f), new Vector3(1f, 1f, 1f), true, Dense(600f));
            child.LinkToNewParent(root, new Vector3(2f, 0f, 0f), Quaternion.Identity);
            WaitForLink(root, child);
            Seconds(0.2f);

            Assert.That(root.DisplacedVolume, Is.EqualTo(1f + 0.0975f).Within(0.01f));
            Assert.That(root.Mass, Is.EqualTo(600f * 1.0975f).Within(600f * 1.0975f * 0.02f));
        }
    }
}

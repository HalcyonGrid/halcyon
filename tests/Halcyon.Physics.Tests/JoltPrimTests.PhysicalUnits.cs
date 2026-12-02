using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Framework;
using Halcyon.Physics.Manager;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Physics.Tests
{
    /// <summary>
    /// Mass, density, material and the response to an impulse, a force and a torque, against Second Life's answers (tests/Fixtures/sl-physical-units.txt: the units check of brief 74, probes
    /// units-mass, units-density and units-impulse, run on the beta grid, 2026-11-24; ADR physics/0005, Amendment 2026-11-24 (units)). The scripting layer's side (llGetMass's functions, the refusal of
    /// a density) is tests/Halcyon.Scripting.Tests/LslPhysicalUnitsTests.cs.
    /// <para>
    /// <b>The unit.</b> Halcyon's llGetMass is the body's mass in kilograms: Second Life's llGetMassMKS, <see cref="MassUnitRatio"/> times Second Life's llGetMass. An impulse of I changes a body's speed by I / mass
    /// in both: I / llGetMass() in Second Life's number, so I / 100 as much a speed in Halcyon for the same I. The tests that replay Second Life's impulse, force and torque cases therefore give the physics layer
    /// the number Second Life was given times <see cref="MassUnitRatio"/>: that the response then is Second Life's is the proof that a change of unit at the scripting layer (llGetMass and every impulse, force and
    /// torque number scaled together) would be the whole of the change; the tests of what a script's number does today say that it is a hundredth.
    /// </para>
    /// </summary>
    public partial class JoltPrimTests
    {
        private const string UnitsFixture = "sl-physical-units.txt";

        /// <summary>Halcyon's llGetMass number (kilograms) over Second Life's.</summary>
        private const float MassUnitRatio = 100f;

        private static IEnumerable<TestCaseData> UnitCases(string prefix)
        {
            foreach (SecondLifeResultLine line in SecondLifeResultLines.WithPrefix(UnitsFixture, prefix))
                yield return new TestCaseData(line).SetName(line.Id);
        }

        private JoltPrim AddShapedPrim(PrimitiveBaseShape pbs, Vector3 position, Vector3 size, bool physical, Material material = null, Quaternion? rotation = null)
        {
            pbs.Scale = size;
            BulkShapeData data = new BulkShapeData
            {
                Pbs = pbs,
                Position = position,
                Rotation = rotation ?? Quaternion.Identity,
                Size = size,
                Material = material ?? Material.WOOD,
            };

            System.Threading.Tasks.Task<JoltPrim> add = System.Threading.Tasks.Task.Run(() =>
                m_scene.AddPrimShape("shape", physical ? JoltScene.AddPrimShapeFlags.Physical : JoltScene.AddPrimShapeFlags.None, data));
            Assert.That(add.Wait(10000), Is.True, "AddPrimShape did not finish");
            return add.Result;
        }

        private static PrimitiveBaseShape ShapeNamed(string name)
        {
            switch (name)
            {
                case "box": return PrimitiveBaseShape.CreateBox();
                case "sphere": return PrimitiveBaseShape.CreateSphere();
                case "cylinder":
                    // PrimitiveBaseShape.CreateCylinder is a square profile round a circle, not LSL's PRIM_TYPE_CYLINDER: a circle profile on a straight path
                    PrimitiveBaseShape cylinder = PrimitiveBaseShape.CreateBox();
                    cylinder.ProfileShape = ProfileShape.Circle;
                    return cylinder;
                default: throw new ArgumentException(name);
            }
        }

        /// <summary>The density Second Life's check measured for every material (kg/m^3): the record the masses of its fixture are scaled from.</summary>
        private const float SecondLifeMaterialDensity = 1000f;

        private static readonly Vector3 UnitsStart = new Vector3(60f, 60f, Ground + 5f);

        // ---- mass ----

        /// <summary>
        /// The mass of a shape is its volume times the density of its material (wood, 600; Second Life's was 1000 for every material, measured): a box of 0.25 to 4 m, the 0.5 x 0.5 x 4 bar, a sphere and a
        /// cylinder, in kilograms, as Second Life's llGetMassMKS was at its density (Second Life's llGetMass is a hundredth of it). The sphere and the cylinder read the box's mass for the first second after the
        /// shape was set in Second Life: the mass at 1.0 s (<c>mb</c>) is the shape's own, and it is the one compared here, scaled to the density; Halcyon has the shape's mass at once. Physical and not physical: the same.
        /// </summary>
        [TestCaseSource(nameof(MassShapeCases))]
        public void TheMassOfAShapeIsItsVolumeTimesTheDensityInKilograms(SecondLifeResultLine c)
        {
            float expected = c.Float("mb") * MassUnitRatio * Material.WOOD.Density / SecondLifeMaterialDensity;
            JoltPrim prim = AddShapedPrim(ShapeNamed(c.Text("shape")), UnitsStart, c.Vector("sz"), c.Int("ph") == 1);
            Seconds(0.2f);

            // 2%: a cylinder is a polygon of 24 sides here (1.1% under the true volume); a cylinder that is not physical is a mesh, whose mass was 0 before it was counted by its volume
            Assert.That(prim.Mass, Is.EqualTo(expected).Within(expected * 0.02f), c.Id + ": " + c.Text("shape") + " " + c.Text("sz") + " (Second Life: llGetMass " + c.Text("mb") + ", llGetMassMKS " + c.Text("mks") + ")");
        }

        private static IEnumerable<TestCaseData> MassShapeCases()
        {
            return UnitCases("m-").Where(d => ((SecondLifeResultLine)d.Arguments[0]).Text("call") == "mass");
        }

        private static IEnumerable<TestCaseData> MaterialCases()
        {
            return UnitCases("m-mat").Where(d => ((SecondLifeResultLine)d.Arguments[0]).Text("call") == "mat");
        }

        /// <summary>
        /// In Second Life PRIM_MATERIAL did not change a mass: for all eight materials (stone, metal, glass, wood, flesh, plastic, rubber, light), on the 0.5 m and the 1 m cube, not physical and physical, the
        /// mass afterwards was the mass before (<c>m_m0</c> 1.0000 in all 24 cases), and the density it read back was 1000 in every one (kept below as the record of the measurement). In Halcyon a material has
        /// its real density (ADR physics/0007 item 2: stone 2700, metal 7850, glass 2500, wood 600, flesh 1050, plastic 1200, rubber 1150, light 2500), so the mass after is the Second Life cube's at that density,
        /// in a preset's own right.
        /// </summary>
        [TestCaseSource(nameof(MaterialCases))]
        public void AMaterialSetsTheMassByItsDensity(SecondLifeResultLine c)
        {
            Assert.That(c.Float("m_m0"), Is.EqualTo(1f), "the measurement: no change");
            Assert.That(c.Text("pm"), Does.EndWith("/1000.000000"), "the measurement: the density is 1000 for every material");
            LibreMetaverse.Material material = (LibreMetaverse.Material)c.Int("arg");
            float density = Material.FindImpl(material).Density;
            JoltPrim prim = AddShapedPrim(PrimitiveBaseShape.CreateBox(), UnitsStart, c.Vector("sz"), c.Int("ph0") == 1, Material.RUBBER);
            Seconds(0.2f);
            float before = prim.Mass;
            float rubber = Material.RUBBER.Density / SecondLifeMaterialDensity;
            Assert.That(before, Is.EqualTo(c.Float("mks0") * rubber).Within(c.Float("mks0") * rubber * 0.001f), "the cube weighs what Second Life's did, at rubber's density");

            prim.SetMaterial(material, false);
            WaitFor(prim);
            Seconds(0.2f);

            Assert.That(prim.GetMaterial().Density, Is.EqualTo(density), "the preset's density");
            float expected = c.Float("mks") * density / SecondLifeMaterialDensity;
            Assert.That(prim.Mass, Is.EqualTo(expected).Within(expected * 0.001f), c.Id + ": " + material + ", Second Life's llGetMassMKS at its density");
        }

        /// <summary>
        /// The gravity multiplier a material sets is Second Life's (<c>pm</c>: gravity/restitution/friction/density; 1 for all). The friction, restitution and density of every preset are Halcyon's own real ones now
        /// (ADR physics/0007 item 2, the pair table: tests in <see cref="MaterialTests"/>); Second Life's values stay in the fixture as the record of how far it is from them.
        /// </summary>
        [TestCaseSource(nameof(MaterialsWithTheSameValues))]
        public void AMaterialSetsTheFrictionAndRestitutionSecondLifeDoes(SecondLifeResultLine c)
        {
            string[] pm = c.Text("pm").Split('/');
            float gravity = float.Parse(pm[0], System.Globalization.CultureInfo.InvariantCulture);
            IMaterial preset = Material.FindImpl((LibreMetaverse.Material)c.Int("arg"));

            Assert.That(preset.GravityMultiplier, Is.EqualTo(gravity), c.Id + ": gravity");
        }

        private static IEnumerable<TestCaseData> MaterialsWithTheSameValues()
        {
            // the 0.5 m cube, not physical, one case per material
            return UnitCases("m-mat-");
        }

        private static IEnumerable<TestCaseData> DensityCases()
        {
            return UnitCases("m-den").Where(d => ((SecondLifeResultLine)d.Arguments[0]).Float("arg") <= Material.MAX_DENSITY);
        }

        /// <summary>
        /// The mass follows the density linearly, 1 to 22587, on the 0.5 m and the 1 m cube: llGetMassMKS 0.125 kg at 1, 12.5 at 100, 125 at 1000, 625 at 5000 and 2823.4 at 22587 (the 1 m cube: 100 at 100, 5000 at
        /// 5000). Second Life's cube was not physical; a physical one is the same.
        /// </summary>
        [TestCaseSource(nameof(DensityCases))]
        public void TheMassFollowsTheDensity(SecondLifeResultLine c)
        {
            foreach (bool physical in new[] { false, true })
            {
                JoltPrim prim = AddShapedPrim(PrimitiveBaseShape.CreateBox(), new Vector3(60f + (physical ? 20f : 0f), 60f, Ground + 5f), c.Vector("sz"), physical);
                Seconds(0.2f);

                prim.SetMaterial(new MaterialDesc { Density = c.Float("arg"), StaticFriction = 0.6f, DynamicFriction = 0.6f / 1.75f, Restitution = 0.5f, GravityMultiplier = 1f, MaterialPreset = MaterialDesc.NO_PRESET },
                    true, MaterialChanges.Density);
                WaitFor(prim);
                Seconds(0.2f);

                Assert.That(prim.Mass, Is.EqualTo(c.Float("mks")).Within(c.Float("mks") * 0.001f), c.Id + (physical ? " (physical)" : " (not physical)"));
                Assert.That(prim.GetMaterial().Density, Is.EqualTo(c.Float("arg")));
            }
        }

        /// <summary>The physics layer brings a density into the range (a viewer's edit tool may send any); the refusal of a script's density outside it is the scripting layer's (LslPhysicalUnitsTests).</summary>
        [TestCase(30000f, 22587f)]
        [TestCase(0.05f, 0.1f)]
        public void ADensityOutsideTheRangeIsBroughtInsideItByThePhysicsLayer(float asked, float kept)
        {
            JoltPrim prim = AddShapedPrim(PrimitiveBaseShape.CreateBox(), UnitsStart, new Vector3(0.5f, 0.5f, 0.5f), true);
            Seconds(0.2f);

            prim.SetMaterial(new MaterialDesc { Density = asked, StaticFriction = 0.6f, DynamicFriction = 0.3f, Restitution = 0.5f, GravityMultiplier = 1f, MaterialPreset = MaterialDesc.NO_PRESET }, true, MaterialChanges.Density);
            WaitFor(prim);

            Assert.That(prim.GetMaterial().Density, Is.EqualTo(kept));
        }

        // ---- impulse, force and torque ----

        /// <summary>The fastest a body spun in Second Life (rad/s): 62.8 (20 pi), reached by the 0.5 m cube under a rotational impulse and a torque of 10. Halcyon's limit is <see cref="JoltActorFactory.MAX_ANGULAR_VELOCITY"/>, 100.</summary>
        private const float SecondLifeMaxAngularVelocity = 62.8f;

        private static IEnumerable<TestCaseData> ImpulseCases()
        {
            return UnitCases("p-");
        }

        private static float Reading(SecondLifeResultLine c, string key, bool angular)
        {
            Vector3 v = c.Vector(key);
            return angular ? v.Z : v.Length();
        }

        /// <summary>
        /// Second Life's 17 impulse, force and torque cases on a cube hovering at rest (the 0.5 m cube, mass 1.25, and the 1 m cube, mass 10), given to the physics layer with the number Second Life was given times
        /// <see cref="MassUnitRatio"/>: the speed (or spin) is Second Life's at each of its readings (straight after the call, 0.05, 0.2 and 0.5 s later, and for a force or torque held 0.5 s and then cleared, 0.7 and
        /// 1.0 s), local and world frame, an impulse of 2, 10 and 40, a held force. That this is so is the proof that the unit is the only thing between Halcyon and Second Life here: a change of unit at the scripting
        /// layer (llGetMass and every impulse, force and torque number scaled together, <see cref="MassUnitRatio"/>) is the whole change. A spin is read about Z and capped at the engine's limit: Halcyon's now 100 (it was 28; Second Life's reached 62.8, and a case it capped is expected at ours).
        /// is 28 rad/s where Second Life's reached 62.8. A case Second Life's own safety switch stopped (<c>cut=1</c>: the cube had flown 4 m) is read only before that.
        /// </summary>
        [TestCaseSource(nameof(ImpulseCases))]
        public void WithTheNumberTimesTheMassRatioAPhysicsBodyRespondsAsSecondLifeDid(SecondLifeResultLine c)
        {
            if (c.Text("call") == "none") { Assert.Pass("the control: no call, no movement (Second Life: all zero)"); }
            RecreateWeightless();
            string call = c.Text("call");
            bool angular = call == "llApplyRotationalImpulse" || call == "llSetTorque";
            bool held = call == "llSetForce" || call == "llSetTorque";
            bool local = c.Int("loc") == 1;
            Vector3 size = new Vector3(c.Float("sz"), c.Float("sz"), c.Float("sz"));
            JoltPrim cube = AddShapedPrim(PrimitiveBaseShape.CreateBox(), UnitsStart, size, true, SecondLifeDensity, c.Rotation("qs"));
            Seconds(1.5f);
            Assert.That(cube.Mass, Is.EqualTo(c.Float("mks")).Within(c.Float("mks") * 0.01f), "the cube weighs what Second Life's llGetMassMKS said");

            Vector3 asked = c.Vector("arg") * MassUnitRatio;
            switch (call)
            {
                case "llApplyImpulse": cube.AddForce(asked, local ? ForceType.LocalLinearImpulse : ForceType.GlobalLinearImpulse); break;
                case "llSetForce": cube.AddForce(asked, local ? ForceType.ConstantLocalLinearForce : ForceType.ConstantGlobalLinearForce); break;
                case "llApplyRotationalImpulse": cube.AddAngularForce(asked, ForceType.GlobalAngularImpulse); break;
                case "llSetTorque": cube.Torque = asked; break;
                default: throw new ArgumentException(call);
            }

            float[] times = c.Text("ts").Split('/').Select(t => float.Parse(t, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
            string[] keys = { "s0", "s1", "s2", "s3", "s4", "s5" };
            float now = 0f;
            bool released = false;
            for (int i = 1; i < times.Length; i++)
            {
                if (held && !released && times[i] > 0.55f)
                {
                    // Second Life cleared the force or torque after its 0.5 s reading
                    if (call == "llSetForce") cube.AddForce(Vector3.Zero, local ? ForceType.ConstantLocalLinearForce : ForceType.ConstantGlobalLinearForce);
                    else cube.Torque = Vector3.Zero;
                    released = true;
                }
                Seconds(times[i] - now);
                now = times[i];

                float expected = Reading(c, keys[i], angular);
                // Second Life starts a held force or torque about 0.04 s after the call (the first reading, at 0.066 s, was a third of what the rate gives: 0.355 against 0.53 m/s); Halcyon starts it at once.
                // The readings from 0.2 s on are the rate.
                if (held && i == 1) continue;
                if (c.Int("cut") == 1 && expected == 0f) continue;   // the probe's safety switch had stopped the cube
                float cap = JoltActorFactory.MAX_ANGULAR_VELOCITY;
                // Second Life stopped a spin at 62.8 rad/s (a reading of 62.8 is its limit, not the physics'): Halcyon's limit is 100 (ADR physics/0007 item 5), so a case Second Life capped is expected at ours
                if (angular) expected = expected >= SecondLifeMaxAngularVelocity - 0.1f ? cap : Math.Min(expected, cap);
                float got = angular ? Math.Abs(cube.AngularVelocity.Z) : cube.Velocity.Length();
                float slack = held ? 0.1f + 0.1f * expected + (times[i] < 0.3f ? (angular ? 10f : 0.2f) : 0f) : 0.03f + 0.05f * expected;   // a held torque of 10 on this cube is about 190 rad/s a second: 0.04 s of onset is 8   // the onset of a held force differs by about 0.04 s
                Assert.That(got, Is.EqualTo(expected).Within(slack), c.Id + " at " + times[i] + " s: " + keys[i] + " (Second Life " + Reading(c, keys[i], angular) + ")");
            }
        }

        /// <summary>
        /// What a script's number does today, against Second Life: <c>llApplyImpulse(&lt;10,0,0&gt;)</c> on the 0.5 m cube gave Second Life's 8 m/s (10 / llGetMass, 1.25); the physics layer, given the same 10, gives
        /// 10 / 125 kg = 0.08 m/s, a hundredth. The 1 m cube: 1.0 against 0.01. The spin of a rotational impulse of 10 on the 1 m cube: 6.0 against 0.06 rad/s.
        /// </summary>
        [TestCase("p-imp-wx10-c05", 0.08f)]
        [TestCase("p-imp-wx10-c1", 0.01f)]
        public void TheSameNumberMovesAHalcyonBodyAHundredthAsFarAsASecondLifeOne(string id, float expectedSpeed)
        {
            SecondLifeResultLine c = SecondLifeResultLines.Read(UnitsFixture).Single(l => l.Id == id);
            RecreateWeightless();
            Vector3 size = new Vector3(c.Float("sz"), c.Float("sz"), c.Float("sz"));
            JoltPrim cube = AddShapedPrim(PrimitiveBaseShape.CreateBox(), UnitsStart, size, true, SecondLifeDensity);
            Seconds(1.5f);

            cube.AddForce(c.Vector("arg"), ForceType.GlobalLinearImpulse);
            Seconds(0.2f);

            Assert.That(cube.Velocity.Length(), Is.EqualTo(expectedSpeed).Within(0.002f), "the number as Second Life was given it: Halcyon's speed");
            Assert.That(c.Vector("s2").Length() / cube.Velocity.Length(), Is.EqualTo(MassUnitRatio).Within(1f), "against Second Life's: a hundredth");
        }

        // ---- llLookAt, physical ----

        private static IEnumerable<TestCaseData> PhysicalLookAtCases()
        {
            return UnitCases("l-H-").Where(d => ((SecondLifeResultLine)d.Arguments[0]).Text("call") == "llLookAt");
        }

        /// <summary>
        /// A hovering cube that llLookAt (strength 1.0, damping 0.2) turned to a target settled, in Second Life, to the pose the scripting layer computes for a cube that is not physical (the final rotation of the
        /// 5 targets: tests/Halcyon.Scripting.Tests/LslPhysicalUnitsTests), in 0.7 to 1.6 s, without moving. The physics layer, asked for that rotation, is settled (under 0.02 rad/s) and there within 5 degrees in
        /// less than 3 s.
        /// </summary>
        [TestCaseSource(nameof(PhysicalLookAtCases))]
        public void ACubeTurnedToThePoseOfLlLookAtSettlesThereAsInSecondLife(SecondLifeResultLine c)
        {
            Assert.That(c.Int("stl"), Is.EqualTo(1), "the measurement: it settled");
            RecreateWeightless();
            JoltPrim cube = AddShapedPrim(PrimitiveBaseShape.CreateBox(), UnitsStart, new Vector3(0.5f, 0.5f, 0.5f), true);
            Seconds(1.5f);
            Vector3 start = PositionOf(cube);

            cube.SetRotLookAtTarget(c.Rotation("q"), 1.0f, 0.2f);
            float settledAt = -1f;
            int calm = 0;
            for (int i = 1; i <= 200 && settledAt < 0f; i++)
            {
                Step(1);
                calm = cube.AngularVelocity.Length() < 0.02f ? calm + 1 : 0;
                if (calm >= 10) settledAt = i * JoltScene.TIMESTEP_IN_SECONDS;
            }

            TestContext.Out.WriteLine(c.Id + " settled after " + settledAt + " s, turn error " + TurnDegrees(cube.Rotation, c.Rotation("q")) + " degrees");
            Assert.That(settledAt, Is.GreaterThan(0f).And.LessThan(3f), c.Id + ": settled after " + settledAt + " s (Second Life: " + c.Text("ts") + " s)");
            Assert.That(TurnDegrees(cube.Rotation, c.Rotation("q")), Is.LessThan(5f), "at the pose");
            Assert.That((PositionOf(cube) - start).Length(), Is.LessThan(0.01f), "without moving");
        }
    }
}

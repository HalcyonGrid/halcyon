using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using Halcyon.Framework;
using Halcyon.Phlox.VM;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// Replays tests/Fixtures/sl-physical-units.txt: Second Life's answers for the units check of physical objects (brief 74: probes units-mass, units-density, units-impulse, units-lookat and
    /// units-size, run on the beta grid, 2026-11-24) as far as the scripting layer decides them: which of a cube's axes llLookAt turns to the target, what PRIM_SIZE and llSetScale do to a
    /// physical and to a non-physical cube, the mass functions' relation to each other, and what llSetPhysicsMaterial does with a density outside its range. What needs stepped physics (the
    /// speed an impulse gives, the settling of a turn) is in tests/Halcyon.Physics.Tests (JoltPrimTests.PhysicalUnits). ADR physics/0005, Amendment 2026-11-24 (units).
    /// </summary>
    [TestFixture]
    public class LslPhysicalUnitsTests : LslGapFixture
    {
        private const string Fixture = "sl-physical-units.txt";

        /// <summary>
        /// Halcyon's llGetMass is the body's mass in kilograms: Second Life's llGetMassMKS, a hundred times Second Life's llGetMass. A recorded difference (ADR physics/0005, Amendment
        /// 2026-11-24): the unit is not changed by this brief.
        /// </summary>
        private const float MassUnitRatio = 100f;

        private static readonly Vector3 Start = new Vector3(100f, 100f, 40f);

        private SceneObjectPart CubeInScene(bool physical, Vector3 size, PrimitiveBaseShape shape = null)
        {
            shape = shape ?? PrimitiveBaseShape.CreateBox();
            shape.Scale = size;
            World.m_physicalPrim = true;   // the test scene is made with physical prims off
            SceneObjectPart part = new SceneObjectPart(Owner, shape, Start, Quaternion.Identity, Vector3.Zero, false);
            part.Name = "Cube";
            part.OwnerID = Owner;
            SceneObjectGroup group = new SceneObjectGroup(part);
            if (physical) part.AddFlag(PrimFlags.Physics);   // as an object stored physical is loaded
            World.AddNewSceneObject(group, false);
            if (physical)
            {
                Assert.That(part.PhysActor, Is.Not.Null, "the setup: the object has a physics body");
                Assert.That(part.PhysActor.IsPhysical, Is.True, "the setup: and it is physical");
            }
            if (part.PhysActor != null) GiveSecondLifeHomeMaterial(part);   // Second Life's density of 1000: the fixture's masses
            return part;
        }

        private static float TurnDegrees(Quaternion a, Quaternion b)
        {
            Quaternion d = a * Quaternion.Inverse(b);
            float s = Math.Min(1f, Math.Abs(d.W) / (float)Math.Sqrt(d.X * d.X + d.Y * d.Y + d.Z * d.Z + d.W * d.W));
            return (float)(2.0 * Math.Acos(s) * 180.0 / Math.PI);
        }

        private static string Lsl(Vector3 v)
        {
            return "<" + v.X.ToString("R", CultureInfo.InvariantCulture) + ", " + v.Y.ToString("R", CultureInfo.InvariantCulture) + ", " + v.Z.ToString("R", CultureInfo.InvariantCulture) + ">";
        }

        private static IEnumerable<TestCaseData> Cases(string prefix)
        {
            foreach (SecondLifeResultLine line in SecondLifeResultLines.WithPrefix(Fixture, prefix))
                yield return new TestCaseData(line).SetName(line.Id);
        }

        // ---- llLookAt ----

        private static IEnumerable<TestCaseData> LookAtTargetCases()
        {
            return Cases("l-").Where(d => ((SecondLifeResultLine)d.Arguments[0]).Text("call") == "llLookAt");
        }

        /// <summary>
        /// Second Life turns the cube's +Z axis to the target (the angle between the local up axis and the direction to the target was 0.00 to 0.21 degrees in all ten cases, the other two axes
        /// 90) and levels it: the +X axis points straight down for a target on the horizon, so the +Y axis (Second Life's "left") is horizontal and a quarter turn from the direction of the target
        /// about the world's Z. The turn is at once for a cube that is not physical (read 0.5 s later) and the cube that is physical settles to the same pose (read after it calmed, 0.7 to 1.6 s).
        /// </summary>
        [TestCaseSource(nameof(LookAtTargetCases))]
        public void LlLookAtPointsTheUpAxisAtTheTargetAndLevelsTheCube(SecondLifeResultLine c)
        {
            Assert.That(c.Float("au"), Is.LessThan(0.3f), "the measurement: +Z points at the target");
            Vector3 size = new Vector3(0.5f, 0.5f, 0.5f);
            SceneObjectPart part = CubeInScene(false, size);
            Vector3 offset = c.Vector("off");

            Run(part, "default { state_entry() { llLookAt(llGetPos() + " + Lsl(offset) + ", 1.0, 0.2); } }");

            Quaternion turned = part.ParentGroup.GroupRotation;
            Vector3 up = Vector3.UnitZ * turned;
            Vector3 left = Vector3.UnitY * turned;
            Vector3 fwd = Vector3.UnitX * turned;
            Vector3 direction = Vector3.Normalize(offset);
            Assert.That(Vector3.Dot(up, direction), Is.GreaterThan(0.99999f), c.Id + ": the +Z axis is at the target");
            Assert.That(TurnDegrees(turned, c.Rotation("q")), Is.LessThan(0.5f), c.Id + ": the same pose as Second Life's, " + c.Text("q") + " (fwd " + fwd + ", left " + left + ", up " + up + ")");
        }

        [TestCase("l-N-rot90")]
        public void LlRotLookAtTurnsACubeThatIsNotPhysicalAtOnce(string id)
        {
            SecondLifeResultLine c = SecondLifeResultLines.Read(Fixture).Single(l => l.Id == id);
            SceneObjectPart part = CubeInScene(false, new Vector3(0.5f, 0.5f, 0.5f));

            Run(part, "default { state_entry() { llRotLookAt(llAxisAngle2Rot(<0, 0, 1>, PI_BY_TWO), 1.0, 0.2); } }");

            Assert.That(TurnDegrees(part.ParentGroup.GroupRotation, c.Rotation("q")), Is.LessThan(0.5f));
        }

        // ---- PRIM_SIZE and llSetScale ----

        private static IEnumerable<TestCaseData> SizeCases(string state)
        {
            return Cases("z-" + state);
        }

        private static string SizeScript(SecondLifeResultLine c)
        {
            string size = Lsl(c.Vector("arg"));
            return c.Text("call") == "llSetScale"
                ? "default { state_entry() { llSetScale(" + size + "); } }"
                : "default { state_entry() { llSetPrimitiveParams([PRIM_SIZE, " + size + "]); } }";
        }

        /// <summary>
        /// A physical cube does not resize by script, shrinking or growing, one side or three, by PRIM_SIZE and by llSetScale, up to 11 m: the size, the mass and the physics flag were as before 1.5 s
        /// later (21 cases of Second Life: 10 on the physical cube, 11 on the one that is not physical). Halcyon takes the same rule, so the 10 m limit of a physical object is not reached by a resize at all.
        /// </summary>
        [TestCaseSource(nameof(PhysicalSizeCases))]
        public void ACallToResizeAPhysicalCubeDoesNothing(SecondLifeResultLine c)
        {
            Assert.That(c.Vector("sc2"), Is.EqualTo(c.Vector("sc0")), "the measurement: nothing changed");
            Assert.That(c.Int("ph2"), Is.EqualTo(1), "the measurement: still physical");
            SceneObjectPart part = CubeInScene(true, c.Vector("sc0"));
            int terse = part.TerseUpdateCounter;

            Run(part, SizeScript(c));

            Assert.That(part.Scale, Is.EqualTo(c.Vector("sc2")), c.Id + ": " + c.Text("call") + " " + c.Text("arg"));
            Assert.That(part.PhysActor.IsPhysical, Is.True, "still physical");
            Assert.That(part.TerseUpdateCounter, Is.EqualTo(terse), "the viewer is told nothing");
            AssertDelay(c);
        }

        private static IEnumerable<TestCaseData> PhysicalSizeCases() { return SizeCases("H"); }
        private static IEnumerable<TestCaseData> NonPhysicalSizeCases() { return SizeCases("N"); }

        /// <summary>A cube that is not physical resizes at once to the size asked, from 0.01 m (the smallest asked) to 11 m, by both calls; its mass follows (Second Life's within a second).</summary>
        [TestCaseSource(nameof(NonPhysicalSizeCases))]
        public void ACallToResizeANonPhysicalCubeResizesItAtOnce(SecondLifeResultLine c)
        {
            SceneObjectPart part = CubeInScene(false, c.Vector("sc0"));

            Run(part, SizeScript(c));

            Assert.That(part.Scale, Is.EqualTo(c.Vector("sc2")).Using(new VectorComparer()), c.Id + ": " + c.Text("call") + " " + c.Text("arg"));
            AssertDelay(c);
        }

        /// <summary>llSetPrimitiveParams forces a 0.2 s delay and llSetScale none (dt 0.222 and 0.000 in every case).</summary>
        private void AssertDelay(SecondLifeResultLine c)
        {
            if (c.Float("dt") >= 0.1f)
            {
                Assert.That(Delays, Has.Count.EqualTo(1), c.Id + ": the forced delay is kept");
                Assert.That(Delays[0], Is.InRange(100, 200));
            }
            else
            {
                Assert.That(Delays, Is.Empty, c.Id + ": no forced delay");
            }
        }

        private sealed class VectorComparer : System.Collections.IComparer
        {
            public int Compare(object x, object y)
            {
                Vector3 a = (Vector3)x, b = (Vector3)y;
                return (Math.Abs(a.X - b.X) < 0.0011f && Math.Abs(a.Y - b.Y) < 0.0011f && Math.Abs(a.Z - b.Z) < 0.0011f) ? 0 : 1;
            }
        }

        // ---- the mass functions ----

        private static IEnumerable<TestCaseData> MassCases()
        {
            return Cases("m-cube").Concat(Cases("m-bar"));
        }

        /// <summary>
        /// Second Life: llGetMass 10 x the volume of a cube, llGetMassMKS 100 times that (the volume x the density of 1000, in kilograms) and llGetObjectMass of the object itself the same number as
        /// llGetMass, physical or not. Halcyon answers kilograms from llGetMass and llGetObjectMass: Second Life's llGetMassMKS, which Halcyon's llGetMassMKS answers too.
        /// </summary>
        [TestCaseSource(nameof(MassCases))]
        public void TheMassFunctionsAnswerKilogramsAndAgreeWithEachOther(SecondLifeResultLine c)
        {
            bool physical = c.Int("ph") == 1;
            Assert.That(c.Float("mks") / c.Float("m"), Is.EqualTo(MassUnitRatio).Within(MassUnitRatio * 0.001f), "the measurement: llGetMassMKS is 100 x llGetMass");
            Assert.That(c.Float("obj"), Is.EqualTo(c.Float("m")), "the measurement: llGetObjectMass is llGetMass");
            SceneObjectPart part = CubeInScene(physical, c.Vector("sz"));
            Interpreter i = Run(part, "string r; default { state_entry() { r = (string)llGetMass() + \"|\" + (string)llGetMassMKS() + \"|\" + (string)llGetObjectMass(llGetKey()); } }");
            string[] answers = ((string)i.ScriptState.Globals[0]).Split('|');
            float mass = float.Parse(answers[0], CultureInfo.InvariantCulture);
            float massMks = float.Parse(answers[1], CultureInfo.InvariantCulture);
            float objectMass = float.Parse(answers[2], CultureInfo.InvariantCulture);

            Assert.That(massMks, Is.EqualTo(c.Float("mks")).Within(c.Float("mks") * 0.001f), c.Id + ": llGetMassMKS as Second Life's");
            Assert.That(mass, Is.EqualTo(massMks), "llGetMass is kilograms in Halcyon (Second Life's: " + c.Float("m") + ", " + MassUnitRatio + " times less)");
            Assert.That(objectMass, Is.EqualTo(mass), "llGetObjectMass of the object itself is llGetMass, as in Second Life");
        }

        // ---- llSetPhysicsMaterial's density ----

        private const string RefusedMessage = "ERROR: Failed to set material properties.";

        private static IEnumerable<TestCaseData> DensityCases()
        {
            return Cases("m-den-").Where(d => ((SecondLifeResultLine)d.Arguments[0]).Float("arg") <= 22587f);
        }

        /// <summary>
        /// 1 to 22587 are accepted and the mass follows the density linearly (the 0.5 m cube: 0.125 kg at 1, 28.2 kg... 2823 kg at 22587; Second Life's llGetMassMKS) on a cube that is not physical and,
        /// as it always did, on one that is physical.
        /// </summary>
        [TestCaseSource(nameof(DensityCases))]
        public void ADensityInTheRangeSetsTheMass(SecondLifeResultLine c)
        {
            foreach (bool physical in new[] { false, true })
            {
                SceneObjectPart part = CubeInScene(physical, c.Vector("sz"));
                float density = c.Float("arg");

                Run(part, "default { state_entry() { llSetPhysicsMaterial(DENSITY, 0.0, 0.0, 0.0, " + density.ToString("R", CultureInfo.InvariantCulture) + "); } }");

                float expected = c.Float("mks");
                Assert.That(SpinWait.SpinUntil(() => Math.Abs(part.PhysActor.Mass - expected) <= expected * 0.001f, 5000), Is.True,
                    c.Id + (physical ? " (physical)" : " (not physical)") + ": the mass is " + expected + " kg (Second Life's llGetMassMKS), it is " + part.PhysActor.Mass);
                Assert.That(Say.Debug, Is.Empty, "no error");
            }
        }

        /// <summary>
        /// llApplyImpulse has no magnitude cap (ADR physics/0007 item 9; it was 20000): with real masses the cap stopped a 1 m metal cube (7850 kg) at 2.5 m/s, and broke a script that scales by llGetMass().
        /// Jolt's own speed limit (500 m/s) is the guard. A script that asks for 5 m/s of a 7850 kg cube gets 5 m/s.
        /// </summary>
        [Test]
        public void ANumberScaledByLlGetMassWorksOnA7850KilogramCube()
        {
            SceneObjectPart cube = CubeInScene(true, new Vector3(1f, 1f, 1f));
            cube.PhysActor.SetMaterial(LibreMetaverse.Material.Metal, false);
            Assert.That(SpinWait.SpinUntil(() => Math.Abs(cube.PhysActor.Mass - 7850f) < 8f, 5000), Is.True, "the setup: a metal cube of a cubic metre weighs " + cube.PhysActor.Mass);

            World.PhysicsScene.Simulating = true;
            Run(cube, "default { state_entry() { llApplyImpulse(<5.0, 0.0, 0.0> * llGetMass(), FALSE); } }");

            Assert.That(SpinWait.SpinUntil(() => cube.PhysActor.Velocity.X > 2.6f, 5000), Is.True, "faster than the old cap allowed (2.5 m/s): " + cube.PhysActor.Velocity);
            Assert.That(cube.PhysActor.Velocity.X, Is.EqualTo(5f).Within(0.5f), "the speed asked for");
        }

        /// <summary>
        /// 30000 is above Second Life's maximum density (22587): the call answers the debug channel with the text below and changes nothing, the density stays 1000 and the mass is as it was. A density
        /// under Halcyon's minimum of 0.1 (Second Life's was 1: a body of 0.1 is stable under the air model, ADR physics/0007 item 2) is refused the same way.
        /// </summary>
        [TestCase(30000f)]
        [TestCase(22587.5f)]
        [TestCase(0.05f)]
        [TestCase(-5f)]
        public void ADensityOutsideTheRangeIsRefusedAndNothingChanges(float density)
        {
            SecondLifeResultLine c = SecondLifeResultLines.Read(Fixture).Single(l => l.Id == "m-den-30000");
            Assert.That(c.Float("m_m0"), Is.EqualTo(1f), "the measurement: the mass did not change");
            Assert.That(c.Text("pm"), Does.EndWith("/1000.000000"), "and the density stayed 1000");
            SceneObjectPart part = CubeInScene(true, c.Vector("sz"));
            float massBefore = part.PhysActor.Mass;

            Interpreter i = Run(part, "string r; default { state_entry() { llSetPhysicsMaterial(DENSITY, 0.0, 0.0, 0.0, " + density.ToString("R", CultureInfo.InvariantCulture) + "); r = llDumpList2String(llGetPhysicsMaterial(), \"/\"); } }");

            Assert.That(Say.Debug, Is.EqualTo(new[] { RefusedMessage }), "the debug channel says what Second Life's said");
            Assert.That(((string)i.ScriptState.Globals[0]).EndsWith("/1000.000000", StringComparison.Ordinal), Is.True, "the density is 1000: " + i.ScriptState.Globals[0]);
            Thread.Sleep(200);   // the physics thread would have changed the mass by now
            Assert.That(part.PhysActor.Mass, Is.EqualTo(massBefore), "the mass is as it was");
            Assert.That(part.PhysActor.GetMaterial().Density, Is.EqualTo(1000f));
        }

        [Test]
        public void ARefusedDensityDoesNotStopTheOtherValuesOfALaterCall()
        {
            SceneObjectPart part = CubeInScene(true, new Vector3(0.5f, 0.5f, 0.5f));

            Run(part, "default { state_entry() { llSetPhysicsMaterial(DENSITY, 0.0, 0.0, 0.0, 30000.0); llSetPhysicsMaterial(DENSITY, 0.0, 0.0, 0.0, 5000.0); } }");

            Assert.That(SpinWait.SpinUntil(() => part.PhysActor.GetMaterial().Density == 5000f, 5000), Is.True);
            Assert.That(Say.Debug, Has.Count.EqualTo(1));
        }
    }
}

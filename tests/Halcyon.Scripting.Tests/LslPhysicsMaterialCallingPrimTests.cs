using System;
using System.Globalization;
using System.Linq;
using System.Threading;
using Halcyon.Phlox.VM;
using Halcyon.Region.Framework.Scenes;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// llSetPhysicsMaterial and llGetPhysicsMaterial take no link number, so they act on the prim that holds the script, for every value of the mask (brief 77, the owner's rule of 2026-11-24: "applies to
    /// the current prim unless it accepts a link number"). Second Life measured the density that way (brief 75, ADR physics/0005 Amendment 2026-11-24 (linkset mass)) and the home values of a prim
    /// (gravity 1.0, restitution 0.5, friction 0.6, density 1000, tests/Fixtures/sl-physical-units.txt); for the other three values of the mask the owner's rule is the rule here. The calls are made
    /// from the root's script and from a child's, on the three-box linkset of the mass check.
    /// </summary>
    [TestFixture]
    public class LslPhysicsMaterialCallingPrimTests : LslLinksetFixture
    {
        /// <summary>Gravity multiplier, restitution, friction, density: llGetPhysicsMaterial's order.</summary>
        private static readonly float[] Home = { 1.0f, 0.5f, 0.6f, 1000f };

        private static string F(float f) { return f.ToString("R", CultureInfo.InvariantCulture); }

        /// <summary>What a script in the prim reads with llGetPhysicsMaterial.</summary>
        private float[] ReadByScript(SceneObjectPart prim)
        {
            Interpreter i = Run(prim, "string r; default { state_entry() { r = llDumpList2String(llGetPhysicsMaterial(), \"|\"); } }");
            return ((string)i.ScriptState.Globals[0]).Split('|').Select(s => float.Parse(s, CultureInfo.InvariantCulture)).ToArray();
        }

        private static void WaitFor(Func<bool> condition, string what)
        {
            Assert.That(SpinWait.SpinUntil(condition, 5000), Is.True, what);
        }

        private static void AssertValues(float[] actual, float[] expected, string whose)
        {
            string[] names = { "gravity multiplier", "restitution", "friction", "density" };
            for (int n = 0; n < 4; n++)
                Assert.That(actual[n], Is.EqualTo(expected[n]).Within(1e-4f), whose + ": " + names[n]);
        }

        [Test]
        public void EveryPrimOfTheKitStartsWithTheHomeValues()
        {
            SceneObjectPart[] kit = Kit(false);
            foreach (SceneObjectPart prim in kit)
                AssertValues(ReadByScript(prim), Home, prim.Name);
        }

        private const float AskedGravity = 2.5f, AskedRestitution = 0.9f, AskedFriction = 1.5f, AskedDensity = 2000f;

        /// <summary>The values after a call with the mask, the first index of <see cref="Home"/> being gravity: only the masked ones are the asked ones.</summary>
        private static float[] Expected(string mask)
        {
            float[] v = (float[])Home.Clone();
            if (mask.Contains("GRAVITY_MULTIPLIER")) v[0] = AskedGravity;
            if (mask.Contains("RESTITUTION")) v[1] = AskedRestitution;
            if (mask.Contains("FRICTION")) v[2] = AskedFriction;
            if (mask.Contains("DENSITY")) v[3] = AskedDensity;
            return v;
        }

        private static string Call(string mask)
        {
            return "default { state_entry() { llSetPhysicsMaterial(" + mask + ", " + F(AskedGravity) + ", " + F(AskedRestitution) + ", " + F(AskedFriction) + ", " + F(AskedDensity) + "); } }";
        }

        private static readonly string[] MaskTexts =
        {
            "GRAVITY_MULTIPLIER", "RESTITUTION", "FRICTION", "DENSITY", "DENSITY | FRICTION | RESTITUTION | GRAVITY_MULTIPLIER", "FRICTION | RESTITUTION",
        };

        /// <summary>
        /// A call from the root's script changes the root's values the mask names and nothing of the children's: the gravity multiplier, the restitution and the friction used to go to every prim of the
        /// object (Second Life measured only the density, and the owner's rule extends it).
        /// </summary>
        [TestCaseSource(nameof(MaskTexts))]
        public void ACallFromTheRootsScriptChangesTheRootAlone(string mask)
        {
            SceneObjectPart[] kit = Kit(true);
            Run(kit[0], Call(mask));

            float[] expected = Expected(mask);
            WaitFor(() => Math.Abs(kit[0].PhysActor.GetMaterial().Density - expected[3]) < 1e-3f
                          && Math.Abs(kit[0].PhysActor.GetMaterial().Restitution - expected[1]) < 1e-4f
                          && Math.Abs(kit[0].PhysActor.GetMaterial().GravityMultiplier - expected[0]) < 1e-4f
                          && Math.Abs(kit[0].PhysActor.GetMaterial().StaticFriction - expected[2]) < 1e-4f, "the root takes the asked values");
            Thread.Sleep(300);   // so that a wrong write to the children has landed

            AssertValues(ReadByScript(kit[0]), expected, "the root");
            AssertValues(ReadByScript(kit[1]), Home, "the first child");
            AssertValues(ReadByScript(kit[2]), Home, "the second child");
        }

        /// <summary>A call from a child's script is that child's, and the root and the other child are as they were.</summary>
        [TestCaseSource(nameof(MaskTexts))]
        public void ACallFromAChildsScriptChangesThatChildAlone(string mask)
        {
            SceneObjectPart[] kit = Kit(true);
            Run(kit[1], Call(mask));

            float[] expected = Expected(mask);
            WaitFor(() => Math.Abs(kit[1].PhysActor.GetMaterial().Density - expected[3]) < 1e-3f
                          && Math.Abs(kit[1].PhysActor.GetMaterial().Restitution - expected[1]) < 1e-4f
                          && Math.Abs(kit[1].PhysActor.GetMaterial().GravityMultiplier - expected[0]) < 1e-4f
                          && Math.Abs(kit[1].PhysActor.GetMaterial().StaticFriction - expected[2]) < 1e-4f, "the child takes the asked values");
            Thread.Sleep(300);

            AssertValues(ReadByScript(kit[1]), expected, "the calling child");
            AssertValues(ReadByScript(kit[0]), Home, "the root");
            AssertValues(ReadByScript(kit[2]), Home, "the other child");
        }

        /// <summary>
        /// A prim is read with its own values: a root and a child that were given different ones each answer their own from llGetPhysicsMaterial (Second Life measured the root's, the home values; a
        /// child is the same call from the child's script).
        /// </summary>
        [Test]
        public void LlGetPhysicsMaterialReadsTheCallingPrimsOwnValues()
        {
            SceneObjectPart[] kit = Kit(false);
            Run(kit[0], "default { state_entry() { llSetPhysicsMaterial(FRICTION | RESTITUTION, 0.0, 0.2, 0.3, 0.0); } }");
            Run(kit[2], "default { state_entry() { llSetPhysicsMaterial(FRICTION | RESTITUTION | GRAVITY_MULTIPLIER, 4.0, 0.8, 1.2, 0.0); } }");
            WaitFor(() => kit[2].PhysActor.GetMaterial().GravityMultiplier == 4.0f && kit[0].PhysActor.GetMaterial().Restitution == 0.2f, "both calls landed");
            Thread.Sleep(200);

            AssertValues(ReadByScript(kit[0]), new[] { 1.0f, 0.2f, 0.3f, 1000f }, "the root");
            AssertValues(ReadByScript(kit[1]), Home, "the first child");
            AssertValues(ReadByScript(kit[2]), new[] { 4.0f, 0.8f, 1.2f, 1000f }, "the second child");
        }
    }
}

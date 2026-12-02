using System;
using System.Globalization;
using System.Threading;
using Halcyon.Framework;
using Halcyon.Phlox.VM;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;
using LibreMetaverse.Packets;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// STATUS_BLOCK_GRAB (this prim) and STATUS_BLOCK_GRAB_OBJECT (the whole object) are two flags (brief 78, the owner's rule of 2026-11-24), set from the root's script and from a child's on the three-box linkset, and the viewer's grab honours both.
    /// </summary>
    [TestFixture]
    public class LslBlockGrabTests : LslLinksetFixture
    {
        /// <summary>What a script in the prim reads with llGetStatus for each of the constants, as digits.</summary>
        private string ReadStatus(SceneObjectPart prim, string constants)
        {
            string source = "string r; default { state_entry() { ";
            foreach (string c in constants.Split(','))
                source += "r += (string)llGetStatus(" + c.Trim() + "); ";
            source += "} }";
            Interpreter i = Run(prim, source);
            return (string)i.ScriptState.Globals[0];
        }

        private const string Grab = "STATUS_BLOCK_GRAB, STATUS_BLOCK_GRAB_OBJECT";

        /// <summary>The flags every prim reads, root first, as "prim flag, object flag" pairs joined by a bar.</summary>
        private string FlagsOfTheKit(SceneObjectPart[] kit)
        {
            return ReadStatus(kit[0], Grab) + "|" + ReadStatus(kit[1], Grab) + "|" + ReadStatus(kit[2], Grab);
        }

        [Test]
        public void NoGrabFlagIsSetAtHome()
        {
            Assert.That(FlagsOfTheKit(Kit(true)), Is.EqualTo("00|00|00"));
        }

        [TestCase(0, "10|00|00")]
        [TestCase(1, "00|10|00")]
        [TestCase(2, "00|00|10")]
        public void StatusBlockGrabIsTheCallingPrimsAlone(int caller, string expected)
        {
            SceneObjectPart[] kit = Kit(true);
            Run(kit[caller], "default { state_entry() { llSetStatus(STATUS_BLOCK_GRAB, TRUE); } }");
            Assert.That(FlagsOfTheKit(kit), Is.EqualTo(expected));
        }

        [TestCase(0)]
        [TestCase(1)]
        [TestCase(2)]
        public void StatusBlockGrabObjectIsTheWholeObjectsFromAnyPrim(int caller)
        {
            SceneObjectPart[] kit = Kit(true);
            Run(kit[caller], "default { state_entry() { llSetStatus(STATUS_BLOCK_GRAB_OBJECT, TRUE); } }");
            Assert.That(FlagsOfTheKit(kit), Is.EqualTo("01|01|01"));
        }

        [Test]
        public void TheTwoFlagsAreClearedEachByItsOwnConstant()
        {
            SceneObjectPart[] kit = Kit(true);
            Run(kit[1], "default { state_entry() { llSetStatus(STATUS_BLOCK_GRAB | STATUS_BLOCK_GRAB_OBJECT, TRUE); } }");
            Assert.That(FlagsOfTheKit(kit), Is.EqualTo("01|11|01"));
            Run(kit[2], "default { state_entry() { llSetStatus(STATUS_BLOCK_GRAB_OBJECT, FALSE); } }");
            Assert.That(FlagsOfTheKit(kit), Is.EqualTo("00|10|00"));
            Run(kit[1], "default { state_entry() { llSetStatus(STATUS_BLOCK_GRAB, FALSE); } }");
            Assert.That(FlagsOfTheKit(kit), Is.EqualTo("00|00|00"));
        }

        /// <summary>The grab target the root's body holds after a viewer's grab of the given prim (zero while none took).</summary>
        private static Vector3 GrabbedTarget(SceneObjectPart[] kit, SceneObjectPart grabbed)
        {
            SceneObjectGroup group = kit[0].ParentGroup;
            Vector3 target = new Vector3(110f, 110f, 45f);
            group.DeGrab(null);
            group.GrabMovement(Vector3.Zero, target, null, grabbed);
            Vector3 held = kit[0].PhysActor.Properties.GrabTarget;
            return held == target ? target : Vector3.Zero;
        }

        private static readonly Vector3 Target = new Vector3(110f, 110f, 45f);

        [Test]
        public void AGrabOfAnyPrimMovesAnObjectWithNoFlag()
        {
            SceneObjectPart[] kit = Kit(true);
            foreach (SceneObjectPart prim in kit)
                Assert.That(GrabbedTarget(kit, prim), Is.EqualTo(Target), "a grab of " + prim.Name);
        }

        /// <summary>The prim flag blocks a grab that lands on that prim and no other (read from the LSL constants: "unlinked prims or the root prim", "all prims across the entire linkset").</summary>
        [TestCase(0)]
        [TestCase(1)]
        [TestCase(2)]
        public void ThePrimFlagBlocksAGrabOfThatPrimAlone(int flagged)
        {
            SceneObjectPart[] kit = Kit(true);
            Run(kit[flagged], "default { state_entry() { llSetStatus(STATUS_BLOCK_GRAB, TRUE); } }");
            for (int n = 0; n < 3; n++)
                Assert.That(GrabbedTarget(kit, kit[n]), Is.EqualTo(n == flagged ? Vector3.Zero : Target), "a grab of " + kit[n].Name + " with the flag on " + kit[flagged].Name);
        }

        [TestCase(0)]
        [TestCase(1)]
        public void TheObjectFlagBlocksAGrabOfEveryPrim(int caller)
        {
            SceneObjectPart[] kit = Kit(true);
            Run(kit[caller], "default { state_entry() { llSetStatus(STATUS_BLOCK_GRAB_OBJECT, TRUE); } }");
            foreach (SceneObjectPart prim in kit)
                Assert.That(GrabbedTarget(kit, prim), Is.EqualTo(Vector3.Zero), "a grab of " + prim.Name);
        }

        [Test]
        public void ClearingTheFlagsLetsTheGrabThrough()
        {
            SceneObjectPart[] kit = Kit(true);
            Run(kit[1], "default { state_entry() { llSetStatus(STATUS_BLOCK_GRAB | STATUS_BLOCK_GRAB_OBJECT, TRUE); } }");
            Assert.That(GrabbedTarget(kit, kit[2]), Is.EqualTo(Vector3.Zero));
            Run(kit[2], "default { state_entry() { llSetStatus(STATUS_BLOCK_GRAB_OBJECT, FALSE); } }");
            Assert.That(GrabbedTarget(kit, kit[2]), Is.EqualTo(Target));
            Assert.That(GrabbedTarget(kit, kit[1]), Is.EqualTo(Vector3.Zero), "the child's own flag still holds");
        }

        /// <summary>The spin of the viewer (control and shift drag) is a grab: the same two flags decide it.</summary>
        [Test]
        public void ASpinIsBlockedByTheSameFlags()
        {
            SceneObjectPart[] kit = Kit(true);
            SceneObjectGroup group = kit[0].ParentGroup;
            Assert.That(group.IsGrabBlockedFor(kit[1]), Is.False);
            Run(kit[1], "default { state_entry() { llSetStatus(STATUS_BLOCK_GRAB, TRUE); } }");
            Assert.That(group.IsGrabBlockedFor(kit[1]), Is.True);
            Assert.That(group.IsGrabBlockedFor(kit[0]), Is.False);
            Run(kit[2], "default { state_entry() { llSetStatus(STATUS_BLOCK_GRAB_OBJECT, TRUE); } }");
            Assert.That(group.IsGrabBlockedFor(kit[0]), Is.True);
        }
    }
}

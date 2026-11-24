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
    /// STATUS_ROTATE_X/Y/Z act on the physical object (the root's body) from any prim's script (brief 78, the owner's rule of 2026-11-24: Second Life's semantics), on the three-box linkset.
    /// </summary>
    [TestFixture]
    public class LslRotationLockTests : LslLinksetFixture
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

        private static Vector3 Locked(SceneObjectPart prim)
        {
            return prim.PhysActor.GetLockedAngularMotion();
        }

        [TestCase(0)]
        [TestCase(1)]
        [TestCase(2)]
        public void AnAxisLockFromAnyPrimLocksTheObjectsBody(int caller)
        {
            SceneObjectPart[] kit = Kit(true);
            Run(kit[caller], "default { state_entry() { llSetStatus(STATUS_ROTATE_X | STATUS_ROTATE_Y, FALSE); } }");

            Assert.That(Locked(kit[0]), Is.EqualTo(new Vector3(1f, 1f, 0f)), "the root's body is locked about X and Y");
            if (caller != 0)
                Assert.That(Locked(kit[caller]), Is.EqualTo(Vector3.Zero), "the child's own record is not where the lock lives");
        }

        [TestCase(0)]
        [TestCase(1)]
        public void LlGetStatusOfTheRotationFlagsReadsTheObjectsLockFromAnyPrim(int caller)
        {
            SceneObjectPart[] kit = Kit(true);
            Assert.That(ReadStatus(kit[1], "STATUS_ROTATE_X, STATUS_ROTATE_Y, STATUS_ROTATE_Z"), Is.EqualTo("111"));
            Run(kit[caller], "default { state_entry() { llSetStatus(STATUS_ROTATE_Z, FALSE); } }");
            foreach (SceneObjectPart prim in kit)
                Assert.That(ReadStatus(prim, "STATUS_ROTATE_X, STATUS_ROTATE_Y, STATUS_ROTATE_Z"), Is.EqualTo("110"), prim.Name);
        }

        [Test]
        public void AChildCanUnlockAnAxisTheRootLocked()
        {
            SceneObjectPart[] kit = Kit(true);
            Run(kit[0], "default { state_entry() { llSetStatus(STATUS_ROTATE_X | STATUS_ROTATE_Y | STATUS_ROTATE_Z, FALSE); } }");
            Assert.That(Locked(kit[0]), Is.EqualTo(new Vector3(1f, 1f, 1f)));
            Run(kit[2], "default { state_entry() { llSetStatus(STATUS_ROTATE_Y, TRUE); } }");
            Assert.That(Locked(kit[0]), Is.EqualTo(new Vector3(1f, 0f, 1f)));
        }
    }
}

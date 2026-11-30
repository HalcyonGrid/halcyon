using System.Threading;
using Halcyon.Framework;
using Halcyon.Phlox.VM;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using NSubstitute;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// <c>llSetStatus</c> and <c>llGetStatus</c> for <c>STATUS_RETURN_AT_EDGE</c> and <c>STATUS_SANDBOX</c> (handoff brief 105 batch S1-11): they used to shout "not implemented" and read as 0. The region's side
    /// (what the flags do) is in <c>ReturnAtEdgeAndSandboxTests</c>; here the script side: set, read back, the object's flag from any prim, and what a script cannot do with it.
    /// </summary>
    [TestFixture]
    public class LslStatusEdgeAndSandboxTests : LslLinksetFixture
    {
        [OneTimeSetUp]
        public void StartThePool()
        {
            // An object's return runs on the simulator's pool (FireAndForget); a unit test has none until it starts one.
            try { Util.InitThreadPool(Util.PoolSelection.Default, 4); }
            catch (System.InvalidOperationException) { }
        }

        [SetUp]
        public void LandSetUp()
        {
            // A move is refused where there is no parcel; the harness scene has no land, so the parcel is a stand-in that is everywhere.
            ILandObject parcel = Substitute.For<ILandObject>();
            parcel.landData.Returns(new LandData { SimwidePrims = 0 });
            parcel.getSimulatorMaxPrimCount(Arg.Any<ILandObject>()).Returns(100000);
            ILandChannel land = Substitute.For<ILandChannel>();
            land.GetLandObject(Arg.Any<float>(), Arg.Any<float>()).Returns(parcel);
            land.GetLandObject(Arg.Any<int>(), Arg.Any<int>()).Returns(parcel);
            World.LandChannel = land;
        }

        private string ReadStatus(SceneObjectPart prim, string constants)
        {
            string source = "string r; default { state_entry() { ";
            foreach (string c in constants.Split(','))
                source += "r += (string)llGetStatus(" + c.Trim() + "); ";
            source += "} }";
            Interpreter i = Run(prim, source);
            return (string)i.ScriptState.Globals[0];
        }

        private SceneObjectGroup Group(Vector3 at, UUID? owner = null)
        {
            UUID who = owner ?? Owner;
            SceneObjectPart part = new SceneObjectPart(who, PrimitiveBaseShape.CreateBox(), at, Quaternion.Identity, Vector3.Zero, false) { Name = "Thing", OwnerID = who };
            SceneObjectGroup group = new SceneObjectGroup(part);
            World.AddNewSceneObject(group, false);
            return group;
        }

        private const string Both = "STATUS_RETURN_AT_EDGE, STATUS_SANDBOX";

        [Test]
        public void TheTwoFlagsAreOffAtHomeAndSecondLifesNumbers()
        {
            SceneObjectGroup g = Group(new Vector3(100f, 100f, 40f));
            Assert.That(ReadStatus(g.RootPart, Both), Is.EqualTo("00"));
            Interpreter i = Run(g.RootPart, "integer a; integer b; default { state_entry() { a = STATUS_RETURN_AT_EDGE; b = STATUS_SANDBOX; } }");
            Assert.That((int)i.ScriptState.Globals[0], Is.EqualTo(0x100));
            Assert.That((int)i.ScriptState.Globals[1], Is.EqualTo(0x020));
        }

        [Test]
        public void SettingEachFlagReadsBackAndShoutsNothing()
        {
            SceneObjectGroup g = Group(new Vector3(100f, 100f, 40f));
            Run(g.RootPart, "default { state_entry() { llSetStatus(STATUS_RETURN_AT_EDGE, TRUE); } }");
            Assert.That(ReadStatus(g.RootPart, Both), Is.EqualTo("10"));
            Run(g.RootPart, "default { state_entry() { llSetStatus(STATUS_SANDBOX, TRUE); } }");
            Assert.That(ReadStatus(g.RootPart, Both), Is.EqualTo("11"));
            Run(g.RootPart, "default { state_entry() { llSetStatus(STATUS_RETURN_AT_EDGE, FALSE); } }");
            Assert.That(ReadStatus(g.RootPart, Both), Is.EqualTo("01"));
            Run(g.RootPart, "default { state_entry() { llSetStatus(STATUS_SANDBOX, FALSE); } }");
            Assert.That(ReadStatus(g.RootPart, Both), Is.EqualTo("00"));
            Assert.That(Say.Debug, Is.Empty, "no \"not implemented\" and nothing else on the debug channel");
        }

        [Test]
        public void BothFlagsInOneCallAreSetTogetherAndTheOthersAreLeftAlone()
        {
            SceneObjectGroup g = Group(new Vector3(100f, 100f, 40f));
            Run(g.RootPart, "default { state_entry() { llSetStatus(STATUS_RETURN_AT_EDGE | STATUS_SANDBOX | STATUS_BLOCK_GRAB, TRUE); } }");
            Assert.That(ReadStatus(g.RootPart, Both + ", STATUS_BLOCK_GRAB, STATUS_DIE_AT_EDGE, STATUS_PHANTOM"), Is.EqualTo("11100"));
            Assert.That(Say.Debug, Is.Empty);
        }

        [Test]
        public void SettingDieAtEdgeDoesNotSetReturnAtEdgeOrTheOtherWayRound()
        {
            SceneObjectGroup g = Group(new Vector3(100f, 100f, 40f));
            Run(g.RootPart, "default { state_entry() { llSetStatus(STATUS_DIE_AT_EDGE, TRUE); } }");
            Assert.That(ReadStatus(g.RootPart, "STATUS_DIE_AT_EDGE, STATUS_RETURN_AT_EDGE"), Is.EqualTo("10"));
            Run(g.RootPart, "default { state_entry() { llSetStatus(STATUS_DIE_AT_EDGE, FALSE); llSetStatus(STATUS_RETURN_AT_EDGE, TRUE); } }");
            Assert.That(ReadStatus(g.RootPart, "STATUS_DIE_AT_EDGE, STATUS_RETURN_AT_EDGE"), Is.EqualTo("01"));
        }

        [TestCase(1)]
        [TestCase(2)]
        public void AChildPrimsScriptSetsTheObjectsFlagAndEveryPrimReadsIt(int caller)
        {
            SceneObjectPart[] kit = Kit(false);
            Run(kit[caller], "default { state_entry() { llSetStatus(STATUS_RETURN_AT_EDGE | STATUS_SANDBOX, TRUE); } }");
            foreach (SceneObjectPart prim in kit)
                Assert.That(ReadStatus(prim, Both), Is.EqualTo("11"), prim.Name);
            Assert.That((kit[0].ObjectFlags & (uint)PrimFlags.ReturnAtEdge) != 0 && (kit[0].ObjectFlags & (uint)PrimFlags.Sandbox) != 0, Is.True, "stored on the root");
        }

        [Test]
        public void TheFlagsComeBackFromTheStoredObjectFlags()
        {
            SceneObjectGroup g = Group(new Vector3(100f, 100f, 40f));
            Run(g.RootPart, "default { state_entry() { llSetStatus(STATUS_RETURN_AT_EDGE | STATUS_SANDBOX, TRUE); } }");
            uint stored = g.RootPart.ObjectFlags;

            SceneObjectGroup loaded = Group(new Vector3(120f, 100f, 40f));
            loaded.RootPart.ObjectFlags = stored;   // what a region does with the database's ObjectFlags when it starts

            Assert.That(ReadStatus(loaded.RootPart, Both), Is.EqualTo("11"));
        }

        [Test]
        public void AScriptFlagsItsOwnObjectAndNoOther()
        {
            SceneObjectGroup mine = Group(new Vector3(100f, 100f, 40f));
            SceneObjectGroup other = Group(new Vector3(100f, 110f, 40f), UUID.Random());
            Run(mine.RootPart, "default { state_entry() { llSetStatus(STATUS_RETURN_AT_EDGE | STATUS_SANDBOX, TRUE); } }");
            Assert.That(ReadStatus(other.RootPart, Both), Is.EqualTo("00"));
            Assert.That(ReadStatus(mine.RootPart, Both), Is.EqualTo("11"));
        }

        [Test]
        public void AFlaggedObjectFlaggedByItsOwnScriptLeavesTheWorldAndIsReturned()
        {
            UUID stranger = UUID.Random();
            SceneObjectGroup g = Group(new Vector3(255f, 100f, 40f), stranger);
            Run(g.RootPart, "default { state_entry() { llSetStatus(STATUS_RETURN_AT_EDGE, TRUE); } }");
            g.SetAbsolutePosition(new Vector3(258f, 100f, 40f), false);
            Assert.That(SpinWait.SpinUntil(() => g.IsDeleted, 5000), Is.True);
        }

        // ---------------------------------------------------------------- the sandbox, set from a script

        [Test]
        public void ASandboxSetByAScriptIsCentredWhereTheObjectWasWhenItWasSet()
        {
            SceneObjectGroup g = Group(new Vector3(100f, 100f, 40f));
            Run(g.RootPart, "default { state_entry() { llSetStatus(STATUS_SANDBOX, TRUE); } }");

            g.SetAbsolutePosition(new Vector3(100f, 150f, 40f), false);
            Assert.That(Vector3.Distance(g.AbsolutePosition, new Vector3(100f, 100f, 40f)), Is.EqualTo(10f).Within(0.01f));

            // set again after it was moved with the flag off: the sphere is where it is then
            Run(g.RootPart, "default { state_entry() { llSetStatus(STATUS_SANDBOX, FALSE); } }");
            g.SetAbsolutePosition(new Vector3(60f, 60f, 40f), false);
            Run(g.RootPart, "default { state_entry() { llSetStatus(STATUS_SANDBOX, TRUE); } }");
            g.SetAbsolutePosition(new Vector3(60f, 100f, 40f), false);
            Assert.That(Vector3.Distance(g.AbsolutePosition, new Vector3(60f, 60f, 40f)), Is.EqualTo(10f).Within(0.01f), "the new centre");
        }

        [Test]
        public void ASandboxedPhysicalObjectThatIsPushedOutIsPutBackAndStopped()
        {
            SceneObjectPart[] kit = Kit(true);
            SceneObjectGroup g = kit[0].ParentGroup;
            Vector3 start = g.AbsolutePosition;
            Run(kit[0], "default { state_entry() { llSetStatus(STATUS_SANDBOX, TRUE); } }");

            g.SetAbsolutePosition(start + new Vector3(30f, 0f, 0f), true);   // the physics engine reports it 30 m off

            Assert.That(Vector3.Distance(g.AbsolutePosition, start), Is.LessThanOrEqualTo(10.01f), "the group is held");
            Assert.That(SpinWait.SpinUntil(() => Vector3.Distance(kit[0].PhysActor.Position, start) <= 10.5f, 5000), Is.True, "and so is the body: it does not go on to the far point");
        }
    }
}

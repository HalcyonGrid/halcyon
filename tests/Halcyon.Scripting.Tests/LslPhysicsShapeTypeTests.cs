using Halcyon.Framework;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// <c>llSetPrimitiveParams</c> with <c>PRIM_PHYSICS_SHAPE_TYPE</c> (issue #117): what it sets and what <c>llGetPrimitiveParams</c> reads back are as they were (the contract of LSL, AGENTS.md rule 6);
    /// the change is that a prim whose type changes marks its object as changed, so the store writes it and a region restart no longer reverts it.
    /// </summary>
    [TestFixture]
    public class LslPhysicsShapeTypeTests : LslGapFixture
    {
        private SceneObjectGroup InSceneAndSaved(SceneObjectPart host)
        {
            World.AddNewSceneObject(host.ParentGroup, false);
            host.ParentGroup.HasGroupChanged = false;
            return host.ParentGroup;
        }

        [Test]
        public void ChangingTheTypeSetsItReadsBackAndMarksTheObjectForSaving()
        {
            SceneObjectPart host = Host();
            SceneObjectGroup group = InSceneAndSaved(host);
            Assert.That(group.HasGroupChanged, Is.False, "the setup: the object is saved");

            object[] g = Run(host, "integer t; default { state_entry() { llSetPrimitiveParams([PRIM_PHYSICS_SHAPE_TYPE, PRIM_PHYSICS_SHAPE_NONE]); t = llList2Integer(llGetPrimitiveParams([PRIM_PHYSICS_SHAPE_TYPE]), 0); } }").ScriptState.Globals;

            Assert.That(host.Shape.PreferredPhysicsShape, Is.EqualTo(PhysicsShapeType.None));
            Assert.That(g[0], Is.EqualTo(1), "PRIM_PHYSICS_SHAPE_NONE reads back");
            Assert.That(group.HasGroupChanged, Is.True, "the new type is written at the next save");
        }

        [Test]
        public void SettingTheTypeItAlreadyHasMarksNothing()
        {
            SceneObjectPart host = Host();
            SceneObjectGroup group = InSceneAndSaved(host);

            Run(host, "default { state_entry() { llSetPrimitiveParams([PRIM_PHYSICS_SHAPE_TYPE, PRIM_PHYSICS_SHAPE_PRIM]); } }");

            Assert.That(host.Shape.PreferredPhysicsShape, Is.EqualTo(PhysicsShapeType.Prim));
            Assert.That(group.HasGroupChanged, Is.False, "no change, no write");
        }

        [Test]
        public void ATypeThatIsNotOneOfTheThreeIsIgnoredAsBefore()
        {
            SceneObjectPart host = Host();
            SceneObjectGroup group = InSceneAndSaved(host);

            Run(host, "default { state_entry() { llSetPrimitiveParams([PRIM_PHYSICS_SHAPE_TYPE, 7]); } }");

            Assert.That(host.Shape.PreferredPhysicsShape, Is.EqualTo(PhysicsShapeType.Prim));
            Assert.That(group.HasGroupChanged, Is.False);
        }

        [Test]
        public void ConvexHullIsSetAndMarksTheObjectToo()
        {
            SceneObjectPart host = Host();
            SceneObjectGroup group = InSceneAndSaved(host);

            Run(host, "default { state_entry() { llSetPrimitiveParams([PRIM_PHYSICS_SHAPE_TYPE, PRIM_PHYSICS_SHAPE_CONVEX]); } }");

            Assert.That(host.Shape.PreferredPhysicsShape, Is.EqualTo(PhysicsShapeType.ConvexHull));
            Assert.That(group.HasGroupChanged, Is.True);
        }
    }
}

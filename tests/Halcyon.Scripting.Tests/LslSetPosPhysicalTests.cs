using Halcyon.Framework;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// <c>llSetPos</c> on a physical object that is not selected does nothing, as in Second Life (measured on the beta grid, handoff check 50; ADR physics/0005, Amendment 2026-11-23):
    /// no placement, no velocity change. A non-physical root and a selected physical object (kinematic) are moved as before.
    /// </summary>
    [TestFixture]
    public class LslSetPosPhysicalTests : LslGapFixture
    {
        private static readonly Vector3 Start = new Vector3(100f, 100f, 40f);

        // The test scene has no parcels, so no object is ever moved to a new position; what shows that the region was asked to move one is the terse update, which a move
        // (even a refused one) always schedules, SceneObjectGroup.UpdateGroupPosition.
        private const string MoveFiveMetres = "default { state_entry() { llSetPos(llGetPos() + <5, 0, 0>); } }";

        private SceneObjectPart BoxInScene(bool physical)
        {
            PrimitiveBaseShape shape = PrimitiveBaseShape.CreateBox();
            shape.Scale = new Vector3(1f, 1f, 1f);
            World.m_physicalPrim = true;   // the test scene is made with physical prims off
            SceneObjectPart part = new SceneObjectPart(Owner, shape, Start, Quaternion.Identity, Vector3.Zero, false);
            part.Name = "Box";
            part.OwnerID = Owner;
            SceneObjectGroup group = new SceneObjectGroup(part);
            if (physical) part.AddFlag(PrimFlags.Physics);   // as an object stored physical is loaded
            World.AddNewSceneObject(group, false);
            if (physical)
            {
                Assert.That(part.PhysActor, Is.Not.Null, "the setup: the object has a physics body");
                Assert.That(part.PhysActor.IsPhysical, Is.True, "the setup: and it is physical");
            }
            return part;
        }

        [Test]
        public void ANonPhysicalRootIsMoved()
        {
            SceneObjectPart part = BoxInScene(false);
            int terse = part.TerseUpdateCounter;

            Run(part, MoveFiveMetres);

            Assert.That(part.TerseUpdateCounter, Is.EqualTo(terse + 1), "the region was asked to move it");
        }

        [Test]
        public void AFreePhysicalRootIsNotMovedAndItsVelocityIsUntouched()
        {
            SceneObjectPart part = BoxInScene(true);
            part.PhysActor.Velocity = new Vector3(2f, 0f, 0f);
            Vector3 velocity = part.PhysActor.Velocity;
            int terse = part.TerseUpdateCounter;

            Run(part, MoveFiveMetres);

            Assert.That(part.ParentGroup.AbsolutePosition, Is.EqualTo(Start), "the region's position did not change");
            Assert.That(part.PhysActor.Position, Is.EqualTo(Start), "and nothing was queued for the body");
            Assert.That(part.PhysActor.Velocity, Is.EqualTo(velocity), "velocity untouched");
            Assert.That(part.TerseUpdateCounter, Is.EqualTo(terse), "the viewer is told nothing: nothing happened");
        }

        [Test]
        public void ASelectedPhysicalRootIsMoved()
        {
            SceneObjectPart part = BoxInScene(true);
            part.ParentGroup.IsSelected = true;
            int terse = part.TerseUpdateCounter;

            Run(part, MoveFiveMetres);

            Assert.That(part.TerseUpdateCounter, Is.GreaterThan(terse), "the region was asked to move it");
        }

        [Test]
        public void TheCallStillSleepsTwoTenthsOfASecondWhenItDoesNothing()
        {
            SceneObjectPart part = BoxInScene(true);

            Run(part, MoveFiveMetres);

            Assert.That(Delays, Has.Count.EqualTo(1), "the forced delay of llSetPos is kept");
            Assert.That(Delays[0], Is.InRange(100, 200));
        }
    }
}

using Halcyon.Framework;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// <c>VEHICLE_FLAG_CAMERA_DECOUPLED</c> (handoff brief 105 batch S1-11). The wiki: the flag has no server-side consequence at all; it sets one bit in the vehicle's object update, which the viewer reads
    /// to decouple a seated avatar's mouselook camera from the vehicle's rotation. It used to shout "not implemented". Now <c>llSetVehicleFlags</c> and <c>llRemoveVehicleFlags</c> set and clear the bit
    /// (<c>PrimFlags.CameraDecoupled</c>) of the object's flags that the region sends, and a vehicle type call (which resets the vehicle's flags) clears it. The bit is runtime state and is never stored: the
    /// vehicle's own flags are what is stored.
    /// </summary>
    [TestFixture]
    public class LslVehicleCameraDecoupledTests : LslLinksetFixture
    {
        private static bool Sent(SceneObjectPart part)
        {
            return (part.GetEffectiveObjectFlags() & PrimFlags.CameraDecoupled) != 0;
        }

        [Test]
        public void SettingTheFlagSetsTheBitTheViewerReadsAndShoutsNothing()
        {
            SceneObjectPart[] kit = Kit(true);
            Assert.That(Sent(kit[0]), Is.False);
            Run(kit[0], "default { state_entry() { llSetVehicleType(VEHICLE_TYPE_CAR); llSetVehicleFlags(VEHICLE_FLAG_CAMERA_DECOUPLED | VEHICLE_FLAG_MOUSELOOK_STEER); } }");
            Assert.That(Sent(kit[0]), Is.True);
            Assert.That(Say.Debug, Is.Empty, "no \"not implemented\"");
        }

        [Test]
        public void RemovingTheFlagClearsTheBitAndOnlyThatFlagDoes()
        {
            SceneObjectPart[] kit = Kit(true);
            Run(kit[0], "default { state_entry() { llSetVehicleFlags(VEHICLE_FLAG_CAMERA_DECOUPLED); } }");
            Run(kit[0], "default { state_entry() { llRemoveVehicleFlags(VEHICLE_FLAG_MOUSELOOK_STEER); } }");
            Assert.That(Sent(kit[0]), Is.True, "another flag's removal leaves it");
            Run(kit[0], "default { state_entry() { llRemoveVehicleFlags(VEHICLE_FLAG_CAMERA_DECOUPLED); } }");
            Assert.That(Sent(kit[0]), Is.False);
        }

        [Test]
        public void ASetOfOtherFlagsDoesNotSetItAndDoesNotClearIt()
        {
            SceneObjectPart[] kit = Kit(true);
            Run(kit[0], "default { state_entry() { llSetVehicleFlags(VEHICLE_FLAG_MOUSELOOK_STEER); } }");
            Assert.That(Sent(kit[0]), Is.False);
            Run(kit[0], "default { state_entry() { llSetVehicleFlags(VEHICLE_FLAG_CAMERA_DECOUPLED); llSetVehicleFlags(VEHICLE_FLAG_MOUSELOOK_BANK); } }");
            Assert.That(Sent(kit[0]), Is.True);
        }

        [Test]
        public void AVehicleTypeCallResetsTheFlagsSoItClearsTheBitToo()
        {
            SceneObjectPart[] kit = Kit(true);
            Run(kit[0], "default { state_entry() { llSetVehicleFlags(VEHICLE_FLAG_CAMERA_DECOUPLED); } }");
            Run(kit[0], "default { state_entry() { llSetVehicleType(VEHICLE_TYPE_CAR); } }");
            Assert.That(Sent(kit[0]), Is.False);
            Run(kit[0], "default { state_entry() { llSetVehicleFlags(VEHICLE_FLAG_CAMERA_DECOUPLED); llSetVehicleType(VEHICLE_TYPE_NONE); } }");
            Assert.That(Sent(kit[0]), Is.False);
        }

        [Test]
        public void AChildsScriptSetsTheObjectsBitAndEveryPrimSendsIt()
        {
            SceneObjectPart[] kit = Kit(true);
            Run(kit[2], "default { state_entry() { llSetVehicleFlags(VEHICLE_FLAG_CAMERA_DECOUPLED); } }");
            Assert.That(Sent(kit[0]), Is.True, "the root, which is where the viewer looks");
        }

        [Test]
        public void TheBitIsNeverStored()
        {
            SceneObjectPart[] kit = Kit(true);
            Run(kit[0], "default { state_entry() { llSetVehicleFlags(VEHICLE_FLAG_CAMERA_DECOUPLED); } }");
            Assert.That(kit[0].ObjectFlags & (uint)PrimFlags.CameraDecoupled, Is.EqualTo(0u), "the database's ObjectFlags and the object XML do not carry it");
        }

        [Test]
        public void AnObjectWithNoPhysicsBodyStillSendsTheBit()
        {
            SceneObjectPart[] kit = Kit(false);
            Run(kit[0], "default { state_entry() { llSetVehicleFlags(VEHICLE_FLAG_CAMERA_DECOUPLED); } }");
            Assert.That(Sent(kit[0]), Is.True);
        }
    }
}

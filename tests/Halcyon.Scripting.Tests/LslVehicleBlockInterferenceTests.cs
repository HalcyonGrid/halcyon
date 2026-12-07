using System.Reflection;
using Halcyon.Framework;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Tests;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// <c>VEHICLE_FLAG_BLOCK_INTERFERENCE</c> (handoff brief 123 item B1): the vehicle an avatar sits on is not pushed (<c>llPushObject</c>) by an attachment that avatar wears. The wiki says no more than that, so the flag
    /// blocks exactly that and nothing else: another avatar's attachment, a pusher that is not worn, and a vehicle the wearer is not on still push as they did. The flag is the vehicle's own (<c>llSetVehicleFlags</c>,
    /// <c>llRemoveVehicleFlags</c>, and a vehicle type call puts it back) and is runtime state, as <c>VEHICLE_FLAG_CAMERA_DECOUPLED</c> is.
    /// </summary>
    [TestFixture]
    public class LslVehicleBlockInterferenceTests : LslLinksetFixture
    {
        private int nextLocalId = 75000;

        private ScenePresence Avatar()
        {
            UUID id = UUID.Random();
            MockClientAPI client = new MockClientAPI { AgentId = id, Scene = World };
            ScenePresence presence = new ScenePresence(World, 256f, client) { UUID = id, LocalId = (uint)nextLocalId++, IsChildAgent = false, Firstname = "Ann", Lastname = "A" };
            presence.Appearance = new AvatarAppearance(UUID.Zero, null, null, AvatarAppearance.GetDefaultVisualParams());
            World.SceneContents.AddScenePresence(presence);
            return presence;
        }

        private static void SitOn(ScenePresence avatar, SceneObjectPart seat)
        {
            typeof(ScenePresence).GetField("m_requestedSitTargetUUID", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(avatar, seat.UUID);
        }

        /// <summary>An object the avatar wears: a prim that is an attachment (a state other than 0) owned by the avatar.</summary>
        private SceneObjectPart WornBy(ScenePresence avatar)
        {
            SceneObjectPart worn = Host(avatar.UUID);
            worn.Shape.PCode = (byte)PCode.Prim;   // the fixture's shape has another code, and an attachment is a prim
            worn.Shape.State = (byte)LibreMetaverse.AttachmentPoint.Chest;
            World.AddNewSceneObject(new SceneObjectGroup(worn), false);
            return worn;
        }

        [Test]
        public void TheConstantHasSecondLifesValue()
        {
            Assert.That(Run("integer a; default { state_entry() { a = VEHICLE_FLAG_BLOCK_INTERFERENCE; } }").ScriptState.Globals[0], Is.EqualTo(0x400));
        }

        [Test]
        public void TheFlagIsSetAndRemovedLikeAnyVehicleFlagAndAVehicleTypeCallClearsIt()
        {
            SceneObjectPart[] kit = Kit(true);
            Assert.That(kit[0].VehicleBlockInterference, Is.False);

            Run(kit[0], "default { state_entry() { llSetVehicleType(VEHICLE_TYPE_CAR); llSetVehicleFlags(VEHICLE_FLAG_BLOCK_INTERFERENCE | VEHICLE_FLAG_MOUSELOOK_STEER); } }");
            Assert.That(kit[0].VehicleBlockInterference, Is.True);

            Run(kit[0], "default { state_entry() { llRemoveVehicleFlags(VEHICLE_FLAG_MOUSELOOK_STEER); } }");
            Assert.That(kit[0].VehicleBlockInterference, Is.True, "another flag's removal leaves it");

            Run(kit[0], "default { state_entry() { llRemoveVehicleFlags(VEHICLE_FLAG_BLOCK_INTERFERENCE); } }");
            Assert.That(kit[0].VehicleBlockInterference, Is.False);

            Run(kit[0], "default { state_entry() { llSetVehicleFlags(VEHICLE_FLAG_BLOCK_INTERFERENCE); llSetVehicleType(VEHICLE_TYPE_CAR); } }");
            Assert.That(kit[0].VehicleBlockInterference, Is.False, "a vehicle type puts the flags back to its own");
        }

        [Test]
        public void AFlagSetFromAChildPrimIsTheObjectsAndAnObjectWithNoBodyKeepsIt()
        {
            SceneObjectPart[] kit = Kit(false);
            Run(kit[2], "default { state_entry() { llSetVehicleFlags(VEHICLE_FLAG_BLOCK_INTERFERENCE); } }");
            Assert.That(kit[0].VehicleBlockInterference, Is.True);
        }

        [Test]
        public void AnAttachmentOfTheAvatarOnTheVehicleDoesNotPushItWhenTheFlagIsSet()
        {
            SceneObjectPart[] kit = Kit(true);
            ScenePresence rider = Avatar();
            SitOn(rider, kit[1]);   // any prim of the vehicle
            SceneObjectPart worn = WornBy(rider);
            LSLSystemAPI pusher = ApiFor(worn);

            Assert.That(pusher.PushBlockedByVehicle(worn, kit[0]), Is.False, "no flag, no block");

            Run(kit[0], "default { state_entry() { llSetVehicleFlags(VEHICLE_FLAG_BLOCK_INTERFERENCE); } }");
            Assert.That(pusher.PushBlockedByVehicle(worn, kit[0]), Is.True);
            Assert.That(pusher.PushBlockedByVehicle(worn, kit[2]), Is.True, "any prim of the vehicle is the vehicle");
        }

        [Test]
        public void NobodyElsesPushIsBlocked()
        {
            SceneObjectPart[] kit = Kit(true);
            Run(kit[0], "default { state_entry() { llSetVehicleFlags(VEHICLE_FLAG_BLOCK_INTERFERENCE); } }");
            ScenePresence rider = Avatar();
            ScenePresence bystander = Avatar();
            SitOn(rider, kit[0]);

            SceneObjectPart riders = WornBy(rider);
            SceneObjectPart strangers = WornBy(bystander);
            SceneObjectPart rezzed = Host();   // an object nobody wears
            World.AddNewSceneObject(new SceneObjectGroup(rezzed), false);

            Assert.That(ApiFor(riders).PushBlockedByVehicle(riders, kit[0]), Is.True, "the setup: the rider's own attachment is blocked");
            Assert.That(ApiFor(strangers).PushBlockedByVehicle(strangers, kit[0]), Is.False, "another avatar's attachment pushes the vehicle");
            Assert.That(ApiFor(rezzed).PushBlockedByVehicle(rezzed, kit[0]), Is.False, "an object that is not worn pushes it");

            SceneObjectPart other = Kit(true)[0];
            Assert.That(ApiFor(riders).PushBlockedByVehicle(riders, other), Is.False, "another vehicle, the rider is not on it (and it has no flag)");
        }
    }
}

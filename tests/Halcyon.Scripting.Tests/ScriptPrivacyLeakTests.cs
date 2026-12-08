using System.Linq;
using System.Reflection;
using Halcyon.Framework;
using Halcyon.Phlox.VM;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Tests;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// The places where a script could still learn of an avatar on a closed parcel (ADR 0049 point 8, found by the review of the build): a push through the key of a hidden avatar's attachment, a count of the sitters
    /// of an object, and a request for permissions. Each answers as it answers for a key that is not in the region.
    /// </summary>
    [TestFixture]
    public class ScriptPrivacyLeakTests : ScriptPrivacyFixture
    {
        [Test]
        public void APushThroughAHiddenAvatarsAttachmentKeyDoesNotPushTheAvatar()
        {
            PrivacyWorld.Avatar av = Resident(Inside, "Ina", "Inside");
            SceneObjectGroup hat = Land.Wear(av, "Hat");
            av.Presence.AddToPhysicalScene(false);
            StepPhysics(2);
            SceneObjectPart host = Object(Outside, Owner, "Pusher");
            FieldInfo impulse = typeof(Halcyon.Physics.JoltCharacter).GetField("_vForces", BindingFlags.NonPublic | BindingFlags.Instance);

            Assert.That(ScriptPrivacy.MaySense(host, av.Presence), Is.False, "setup: the avatar is hidden from the script");
            Run(host, "default { state_entry() { llPushObject(\"" + hat.UUID + "\", <200.0, 0.0, 0.0>, ZERO_VECTOR, FALSE); } }");
            StepPhysics(1);
            float x = ((Vector3)impulse.GetValue(av.Presence.PhysicsActor)).X;
            Assert.That(x, Is.EqualTo(0f), "a push through a hidden avatar's attachment key reaches the hidden avatar");
        }

        [Test]
        public void TheSitCountOfAnObjectDoesNotCountAHiddenSitter()
        {
            SceneObjectPart seat = Object(new Vector3(30f, 120f, 30f), UUID.Random(), "Bench");   // on the closed parcel, someone else's
            SceneObjectPart host = Object(Outside, Owner, "Reader");
            string empty = Ask(host, "llList2CSV(llGetObjectDetails(\"" + seat.UUID + "\", [OBJECT_SIT_COUNT]))");

            PrivacyWorld.Avatar av = Resident(Inside, "Ina", "Inside");
            SitOn(av.Presence, seat);
            seat.ParentGroup.AddSeatedAvatar(seat.UUID, av.Presence, false);
            Assert.That(ScriptPrivacy.MaySense(host, av.Presence), Is.False, "setup: the avatar is hidden from the script");

            string withHidden = Ask(host, "llList2CSV(llGetObjectDetails(\"" + seat.UUID + "\", [OBJECT_SIT_COUNT]))");
            Assert.That(withHidden, Is.EqualTo(empty), "a hidden avatar seated on a visible object is counted by OBJECT_SIT_COUNT");
        }

        [Test]
        public void TheSitCountOfAnObjectStillCountsASitterOfTheScriptsOwnObject()
        {
            PrivacyWorld.Avatar av = Resident(Inside, "Ina", "Inside");
            SceneObjectPart seat = Object(new Vector3(30f, 120f, 30f), UUID.Random(), "Bench");
            SitOn(av.Presence, seat);
            seat.ParentGroup.AddSeatedAvatar(seat.UUID, av.Presence, false);

            // the script is in the object the avatar sits on: the sitter is visible to it whatever the zones are
            Assert.That(Ask(seat, "llList2CSV(llGetObjectDetails(llGetKey(), [OBJECT_SIT_COUNT]))"), Is.EqualTo("1"));
        }

        [Test]
        public void ARequestForPermissionsOfAHiddenAvatarAnswersAsForAnAbsentOne()
        {
            SceneObjectPart host = Object(Outside, Owner, "Asker");
            UUID item = UUID.Random();
            host.Inventory.AddInventoryItem(new TaskInventoryItem
            {
                ItemID = item, Name = "script", OwnerID = Owner, CreatorID = Owner, ParentID = host.UUID, ParentPartID = host.UUID, Type = (int)AssetType.LSLText, InvType = (int)InventoryType.LSL,
            }, false, false);
            string ask = "default { state_entry() { llRequestPermissions(\"{K}\", PERMISSION_TRIGGER_ANIMATION); } }";

            Engine.PostedScriptEvents.Clear();
            Interpreter absentRun = Run(host, ask.Replace("{K}", UUID.Random().ToString()), item);
            var absent = Engine.PostedScriptEvents.Where(e => e.Event.EventName == "run_time_permissions").Select(e => (int)e.Event.Params[0]).ToArray();
            Halcyon.Phlox.VM.RuntimeState.Status absentState = absentRun.ScriptState.RunState;

            PrivacyWorld.Avatar av = Resident(Inside, "Ina", "Inside");
            Assert.That(ScriptPrivacy.MaySense(host, av.Presence), Is.False, "setup: the avatar is hidden from the script");
            Engine.PostedScriptEvents.Clear();
            Interpreter hiddenRun = Run(host, ask.Replace("{K}", av.Id.ToString()), item);
            var hidden = Engine.PostedScriptEvents.Where(e => e.Event.EventName == "run_time_permissions").Select(e => (int)e.Event.Params[0]).ToArray();

            Assert.That(absent, Is.EqualTo(new[] { 0 }), "setup: a key not in the region is refused at once");
            Assert.That(hidden, Is.EqualTo(absent), "a hidden avatar's key is not refused at once (its viewer is asked instead): the script learns the avatar is in the region");
            Assert.That(hiddenRun.ScriptState.RunState, Is.EqualTo(absentState), "a hidden avatar's key makes the script sleep as an absent key does");
            Assert.That(av.Viewer.ScriptQuestions, Is.Empty, "the hidden avatar's viewer is not asked");
        }
    }
}

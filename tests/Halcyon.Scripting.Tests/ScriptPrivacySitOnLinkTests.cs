using Halcyon.Framework;
using Halcyon.Phlox.VM;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Tests;
using Halcyon.Scripting.Shared.ScriptBase;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// <c>llSitOnLink</c> and the closed parcel (ADR 0049 point 8, ADR scripting/0008 point 6): the avatar of the call is looked up through the one filter, so an avatar this script may not see is answered as an
    /// avatar that is not in the region: <c>SIT_INVALID_AGENT</c>, at the same step, with the same sleep, and the avatar is not seated, not asked for anything and not told, even when it granted the script the
    /// permission before it was hidden (the permission is not a way to learn that a hidden avatar is there, nor to move it).
    /// </summary>
    [TestFixture]
    public class ScriptPrivacySitOnLinkTests : ScriptPrivacyFixture
    {
        private const int SitInvalidAgent = -4;

        private SceneObjectPart Seat()
        {
            SceneObjectPart seat = Object(Outside, Owner, "Seat");
            seat.SetSitTarget(true, new Vector3(0f, 0f, 0.5f), Quaternion.Identity, false);
            return seat;
        }

        /// <summary>A script item in the host that the avatar granted <c>HAL_PERMISSION_FORCE_SIT</c> (any avatar may).</summary>
        private static UUID GrantedBy(SceneObjectPart host, UUID granter)
        {
            UUID item = UUID.Random();
            host.Inventory.AddInventoryItem(new TaskInventoryItem
            {
                ItemID = item, Name = "script" + item, Type = (int)AssetType.LSLText, InvType = (int)InventoryType.LSL, AssetID = UUID.Random(), OwnerID = host.OwnerID,
                PermsGranter = granter, PermsMask = ScriptBaseClass.HAL_PERMISSION_FORCE_SIT, BasePermissions = uint.MaxValue, CurrentPermissions = uint.MaxValue, NextPermissions = uint.MaxValue,
            }, false, false);
            return item;
        }

        private Interpreter Sit(SceneObjectPart host, UUID item, UUID agent)
        {
            return Run(host, "integer r; default { state_entry() { r = llSitOnLink(\"" + agent + "\", LINK_THIS); } }", item);
        }

        [Test]
        public void AHiddenAvatarThatGrantedThePermissionIsAnsweredAsAnAbsentOneAndIsNotSeated()
        {
            SceneObjectPart host = Seat();
            PrivacyWorld.Avatar visible = Resident(Outside2, "Vera", "Visible");
            PrivacyWorld.Avatar hidden = Resident(Inside, "Ina", "Inside");
            Assert.That(ScriptPrivacy.MaySense(host, visible.Presence), Is.True, "the setup");
            Assert.That(ScriptPrivacy.MaySense(host, hidden.Presence), Is.False, "the setup: the avatar is hidden from the script");

            Interpreter control = Sit(host, GrantedBy(host, visible.Id), visible.Id);
            Assert.That((int)control.ScriptState.Globals[0], Is.EqualTo(1), "the setup: an avatar the script may see, that granted the permission, is seated");
            visible.Presence.StandUp(false, true);   // the seat is free again
            Interpreter absent = Sit(host, GrantedBy(host, UUID.Random()), UUID.Random());
            Interpreter answered = Sit(host, GrantedBy(host, hidden.Id), hidden.Id);

            Assert.That((int)absent.ScriptState.Globals[0], Is.EqualTo(SitInvalidAgent), "the setup: a key that is not in the region");
            Assert.That((int)answered.ScriptState.Globals[0], Is.EqualTo(SitInvalidAgent), "a hidden avatar is not there for the script");
            Assert.That(answered.ScriptState.RunState, Is.EqualTo(absent.ScriptState.RunState), "the same timing: the call sleeps as it does for a key that is not in the region");
            Assert.That(hidden.Presence.GetPosInfo().Parent, Is.Null, "the hidden avatar is not seated");
            Assert.That(hidden.Viewer.ScriptQuestions, Is.Empty, "and nothing was asked of it");
            Assert.That(Say.Debug, Is.Empty, "and nothing is said on the debug channel that is not said for a key that is not in the region");
        }
    }
}

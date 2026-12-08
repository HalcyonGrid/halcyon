using System;
using Halcyon.Framework;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Tests;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// What a script sees of the four movement states and of "Stop Animating Me" (handoff brief 123 item B9b): <c>llGetAnimation</c> answers "Striding", "Turning Left", "Turning Right" and "Taking Off" (the wiki's
    /// table), the animation of each is the state's default or the override of the state, and after a viewer revoked the animation permissions <c>llGetPermissions</c> and <c>llGetPermissionsKey</c> answer the new
    /// state at once, <c>llSetAnimationOverride</c> shouts the permission error and no <c>run_time_permissions</c> event is posted.
    /// </summary>
    [TestFixture]
    public class LslMovementStateTests : LslGapFixture
    {
        private const int OverrideAnimations = 32768;
        private const int TriggerAnimation = 16;
        private const int TakeControls = 4;
        private int nextLocalId = 93000;
        private readonly UUID walkAsset = UUID.Random();

        [SetUp]
        public void LoadTheTable()
        {
            AnimationTable.Load();
        }

        private (ScenePresence Presence, MockClientAPI Client) Avatar()
        {
            UUID uuid = UUID.Random();
            var client = new MockClientAPI { AgentId = uuid, Scene = World };
            ScenePresence presence = new ScenePresence(World, 256f, client) { UUID = uuid, LocalId = (uint)nextLocalId++, IsChildAgent = false, Firstname = "Ani", Lastname = "Mate" };
            presence.RegisterToEvents();
            presence.Appearance = new AvatarAppearance(UUID.Zero, null, null, AvatarAppearance.GetDefaultVisualParams());
            typeof(ScenePresence).GetField("m_regionHandle", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).SetValue(presence, World.RegionInfo.RegionHandle);   // as a logged-in avatar has it
            presence.AgentInRegion = AgentInRegionFlags.FullyInRegion;
            World.SceneContents.AddScenePresence(presence);
            return (presence, client);
        }

        private (SceneObjectPart host, UUID item) Granted(UUID granter, int mask, bool worn = false)
        {
            SceneObjectPart host = SceneUtil.RandomSOP("Root", (uint)nextLocalId++);
            host.OwnerID = worn ? granter : Owner;
            host.RegionHandle = World.RegionInfo.RegionHandle;
            World.AddNewSceneObject(new SceneObjectGroup(host), false);
            host.Shape.PCode = (byte)PCode.Prim;
            if (worn)
                host.Shape.State = 6;
            UUID item = UUID.Random();
            host.Inventory.AddInventoryItem(new TaskInventoryItem
            {
                ItemID = item, Name = "script", Type = (int)AssetType.LSLText, InvType = (int)InventoryType.LSL, AssetID = UUID.Random(), PermsGranter = mask == 0 ? UUID.Zero : granter, PermsMask = mask,
            }, false, false);
            host.Inventory.AddInventoryItem(new TaskInventoryItem { ItemID = UUID.Random(), Name = "my_walk", Type = (int)AssetType.Animation, InvType = (int)InventoryType.Animation, AssetID = walkAsset }, false, false);
            return (host, item);
        }

        private string Ask(SceneObjectPart host, UUID item, string expression)
        {
            return (string)Run(host, "string r; default { state_entry() { r = " + expression + "; } }", item).ScriptState.Globals[0];
        }

        // ---- llGetAnimation

        [TestCase("STRIDE", "Striding")]
        [TestCase("TURNLEFT", "Turning Left")]
        [TestCase("TURNRIGHT", "Turning Right")]
        [TestCase("TAKEOFF", "Taking Off")]
        [TestCase("HOVER_UP", "Hovering Up")]
        [TestCase("WALK", "Walking")]
        public void LlGetAnimationAnswersTheStateTheAvatarIsIn(string movement, string expected)
        {
            var (avatar, _) = Avatar();
            var (host, item) = Granted(avatar.UUID, TakeControls);
            avatar.TrySetMovementAnimation(movement);

            Assert.That(Ask(host, item, "llGetAnimation(\"" + avatar.UUID + "\")"), Is.EqualTo(expected));
        }

        [TestCase("STRIDE", "Striding", "stride")]
        [TestCase("TURNLEFT", "Turning Left", "turnleft")]
        [TestCase("TURNRIGHT", "Turning Right", "turnright")]
        [TestCase("TAKEOFF", "Taking Off", "hover_up")]
        public void AnOverrideOfTheStateIsPlayedAndLlGetAnimationStillAnswersTheState(string movement, string state, string builtin)
        {
            var (avatar, _) = Avatar();
            var (host, item) = Granted(avatar.UUID, OverrideAnimations | TriggerAnimation, worn: true);
            Run(host, "default { state_entry() { llSetAnimationOverride(\"" + state + "\", \"my_walk\"); } }", item);
            UUID asset = walkAsset;

            avatar.TrySetMovementAnimation(movement);

            Assert.That(avatar.Animations.DefaultAnimation.AnimID, Is.EqualTo(asset), "the script's animation is played in the state");
            Assert.That(Ask(host, item, "llGetAnimation(\"" + avatar.UUID + "\")"), Is.EqualTo(state));
            Assert.That(Ask(host, item, "llGetAnimationOverride(\"" + state + "\")"), Is.EqualTo("my_walk"));

            Run(host, "default { state_entry() { llResetAnimationOverride(\"" + state + "\"); } }", item);
            Assert.That(avatar.Animations.DefaultAnimation.AnimID, Is.EqualTo(AnimationSet.Animations.AnimsUUID[movement == "TAKEOFF" ? "HOVER_UP" : movement]), "reset: the state's default again, at once");
            Assert.That(Ask(host, item, "llGetAnimationOverride(\"" + state + "\")"), Is.EqualTo(builtin));
        }

        // ---- after Stop Animating Me

        [Test]
        public void AfterTheViewerRevokedLlGetPermissionsAnswersTheNewMaskAtOnce()
        {
            var (avatar, client) = Avatar();
            var (host, item) = Granted(avatar.UUID, OverrideAnimations | TriggerAnimation | TakeControls);

            client.RaiseRevokePermissions(World.RegionInfo.RegionID, (uint)(OverrideAnimations | TriggerAnimation));

            Assert.That(Ask(host, item, "(string)llGetPermissions()"), Is.EqualTo(TakeControls.ToString()));
            Assert.That(Ask(host, item, "llGetPermissionsKey()"), Is.EqualTo(avatar.UUID.ToString()), "another permission is still held from the avatar");
        }

        [Test]
        public void WithNothingLeftTheGranterIsNull()
        {
            var (avatar, client) = Avatar();
            var (host, item) = Granted(avatar.UUID, OverrideAnimations | TriggerAnimation);

            client.RaiseRevokePermissions(World.RegionInfo.RegionID, (uint)(OverrideAnimations | TriggerAnimation));

            Assert.That(Ask(host, item, "(string)llGetPermissions()"), Is.EqualTo("0"));
            Assert.That(Ask(host, item, "llGetPermissionsKey()"), Is.EqualTo(UUID.Zero.ToString()));
        }

        [Test]
        public void ASetAfterTheRevokeShoutsAndChangesNothing()
        {
            var (avatar, client) = Avatar();
            var (host, item) = Granted(avatar.UUID, OverrideAnimations | TriggerAnimation);
            client.RaiseRevokePermissions(World.RegionInfo.RegionID, (uint)(OverrideAnimations | TriggerAnimation));
            avatar.TrySetMovementAnimation("WALK");

            Run(host, "default { state_entry() { llSetAnimationOverride(\"Walking\", \"my_walk\"); } }", item);

            Assert.That(Say.Debug, Has.Count.EqualTo(1));
            Assert.That(Say.Debug[0], Does.Contain("llSetAnimationOverride").And.Contain("PERMISSION_OVERRIDE_ANIMATIONS"));
            Assert.That(avatar.Animations.DefaultAnimation.AnimID, Is.EqualTo(AnimationSet.Animations.AnimsUUID["WALK"]));
        }

        [Test]
        public void ARequestAfterTheRevokeIsAskedAgainAndAGrantIsGrantedAgain()
        {
            var (avatar, client) = Avatar();
            var (host, item) = Granted(avatar.UUID, OverrideAnimations, worn: true);
            var (loose, looseItem) = Granted(avatar.UUID, OverrideAnimations);
            client.RaiseRevokePermissions(World.RegionInfo.RegionID, (uint)OverrideAnimations);   // one region-wide revoke: a second inside the second is dropped
            Assert.That(Ask(host, item, "(string)llGetPermissions()"), Is.EqualTo("32768"), "the object is worn by the avatar: the region's id does not revoke it");
            Assert.That(Ask(loose, looseItem, "(string)llGetPermissions()"), Is.EqualTo("0"));

            var (worn, wornItem) = Granted(avatar.UUID, 0, worn: true);
            Run(worn, "default { state_entry() { llRequestPermissions(llGetOwner(), PERMISSION_OVERRIDE_ANIMATIONS); } }", wornItem);
            Assert.That(Ask(worn, wornItem, "(string)llGetPermissions()"), Is.EqualTo("32768"), "a worn object is granted it on request, as before");
        }
    }
}

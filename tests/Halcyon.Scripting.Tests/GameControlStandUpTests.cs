using System.Reflection;
using Halcyon.Framework;
using Halcyon.Region.CoreModules.Agent.SceneView;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NSubstitute;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// What a seat's implicit permissions do when the avatar stands up (review of brief 123 item B8, finding S2; the owner decided on 2026-12-08): <c>PERMISSION_GAME_CONTROL</c>, <c>PERMISSION_TRACK_CAMERA</c>,
    /// <c>PERMISSION_TAKE_CONTROLS</c> and <c>PERMISSION_CONTROL_CAMERA</c> that the seat granted without a dialog end with the seat; what the avatar granted through the viewer's dialog stays, and so does
    /// <c>PERMISSION_TRIGGER_ANIMATION</c>, which the usual unsit handlers still need. A worn object dropped to the ground loses what the wearing granted in the same way.
    /// </summary>
    [TestFixture]
    public class GameControlStandUpTests : LslGapFixture
    {
        private const int GameControl = 0x100000;
        private int nextLocalId = 96000;

        private sealed class NoModule : IGameControlModule
        {
            public void NoteGrant(UUID avatar, UUID part, UUID item) { }
            public void NoteScriptLoaded(UUID part, UUID item) { }
            public GameControlOutcome ApplyAsFromViewer(UUID agent, GameControlState state) { return GameControlOutcome.Changed; }
            public bool Keep(UUID agent, GameControlState state) { return true; }
            public GameControlState LatestOf(UUID agent) { return null; }
            public void ResumeAfterTransit(UUID agent) { }
            public void DropState(UUID agent) { }
        }

        [SetUp]
        public void SetUpModule()
        {
            World.RegisterModuleInterface<IGameControlModule>(new NoModule());
            World.RegisterModuleInterface<IUrlModule>(Substitute.For<IUrlModule>());
        }

        private (ScenePresence Presence, MockClientAPI Client) Avatar()
        {
            UUID uuid = UUID.Random();
            var client = new MockClientAPI { AgentId = uuid, Scene = World };
            ScenePresence presence = new ScenePresence(World, 256f, client) { UUID = uuid, LocalId = (uint)nextLocalId++, IsChildAgent = false, Firstname = "Pad", Lastname = "Dle" };
            typeof(ScenePresence).GetField("m_sceneView", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(presence, new SceneView(presence, false));
            presence.RegisterToEvents();
            presence.Appearance = new AvatarAppearance(UUID.Zero, null, null, AvatarAppearance.GetDefaultVisualParams());
            presence.AgentInRegion = AgentInRegionFlags.FullyInRegion;
            World.SceneContents.AddScenePresence(presence);
            presence.AbsolutePosition = new Vector3(100f, 128f, 30f);
            presence.AddToPhysicalScene(false);
            return (presence, client);
        }

        private const int TakeControls = 0x4;
        private const int TriggerAnimation = 0x10;
        private const int TrackCamera = 0x400;
        private const int ControlCamera = 0x800;
        private const int Attach = 0x20;

        private (ScenePresence Sitter, MockClientAPI Client, SceneObjectPart Root, UUID Item) Seat()
        {
            var (sitter, client) = Avatar();
            SceneObjectPart root = new SceneObjectPart(Owner, PrimitiveBaseShape.CreateBox(), new Vector3(100f, 128f, 25f), Quaternion.Identity, Vector3.Zero, false) { Name = "root", LocalId = (uint)nextLocalId++ };
            root.SetSitTarget(true, new Vector3(0f, 0f, 0.5f), Quaternion.Identity, false);
            World.AddNewSceneObject(new SceneObjectGroup(root), false);
            UUID item = UUID.Random();
            root.Inventory.AddInventoryItem(new TaskInventoryItem
            {
                ItemID = item, Name = "script", Type = (int)AssetType.LSLText, InvType = (int)InventoryType.LSL, AssetID = UUID.Random(), PermsGranter = UUID.Zero, PermsMask = 0,
            }, false, false);
            sitter.HandleAgentRequestSit(client, sitter.UUID, root.UUID, Vector3.Zero);
            return (sitter, client, root, item);
        }

        private void Ask(SceneObjectPart root, UUID item, UUID avatar, string mask)
        {
            Run(root, "default { state_entry() { llRequestPermissions(\"" + avatar + "\", " + mask + "); } }", item);
        }

        private static TaskInventoryItem Item(SceneObjectPart root, UUID item)
        {
            lock (root.TaskInventory)
                return root.TaskInventory[item];
        }

        [Test]
        public void ASeatsImplicitGrantEndsWhenTheAvatarStandsUp()
        {
            var (sitter, client, root, item) = Seat();
            Ask(root, item, sitter.UUID, "PERMISSION_GAME_CONTROL");
            Assert.That(client.ScriptQuestions, Is.Empty, "the seat granted it with no dialog (the setup)");
            Assert.That(Item(root, item).PermsMask & GameControl, Is.EqualTo(GameControl), "the setup");

            sitter.StandUp(false, true);

            Assert.That(Item(root, item).PermsMask & GameControl, Is.EqualTo(0),
                "the object the avatar stood up from is now 'any other object', which ADR scripting/0009 point 4 says must ask through the viewer's dialog");
            Assert.That(Item(root, item).PermsGranter, Is.EqualTo(UUID.Zero), "the granter goes with the last bit");
        }

        [TestCase("PERMISSION_GAME_CONTROL", GameControl)]
        [TestCase("PERMISSION_TRACK_CAMERA", TrackCamera)]
        [TestCase("PERMISSION_TAKE_CONTROLS", TakeControls)]
        [TestCase("PERMISSION_CONTROL_CAMERA", ControlCamera)]
        public void StandingUpRevokesEachOfTheFourAndLeavesTheAnimationPermission(string name, int bit)
        {
            var (sitter, client, root, item) = Seat();
            Ask(root, item, sitter.UUID, name + " | PERMISSION_TRIGGER_ANIMATION");
            Assert.That(Item(root, item).PermsMask, Is.EqualTo(bit | TriggerAnimation), "the setup: both granted by the seat");

            sitter.StandUp(false, true);

            Assert.That(Item(root, item).PermsMask, Is.EqualTo(TriggerAnimation), "the permission to stop the sit animation is kept: seat scripts do it in changed(CHANGED_LINK) after the unsit");
            Assert.That(Item(root, item).PermsGranter, Is.EqualTo(sitter.UUID));
        }

        [Test]
        public void AllFourGoAtOnceAndAMaskOfNothingElseEmptiesTheGrant()
        {
            var (sitter, _, root, item) = Seat();
            Ask(root, item, sitter.UUID, "PERMISSION_GAME_CONTROL | PERMISSION_TRACK_CAMERA | PERMISSION_TAKE_CONTROLS | PERMISSION_CONTROL_CAMERA");

            sitter.StandUp(false, true);

            Assert.That(Item(root, item).PermsMask, Is.EqualTo(0));
            Assert.That(Item(root, item).PermsGranter, Is.EqualTo(UUID.Zero));
        }

        [Test]
        public void ABitTheAvatarGrantedThroughTheViewersDialogSurvivesTheStand()
        {
            var (sitter, client, root, item) = Seat();
            Ask(root, item, sitter.UUID, "PERMISSION_GAME_CONTROL | PERMISSION_ATTACH");   // the attach bit is not implicit: the viewer asks for all of it
            Assert.That(client.ScriptQuestions, Has.Count.EqualTo(1), "the setup: a dialog");
            client.AnswerScript(root.UUID, item, GameControl | Attach);

            sitter.StandUp(false, true);

            Assert.That(Item(root, item).PermsMask, Is.EqualTo(GameControl | Attach), "the avatar said yes in so many words, and standing up does not take it back");
        }

        [Test]
        public void AnotherAvatarsGrantIsNotTouchedByThisOnesStand()
        {
            var (sitter, _, root, item) = Seat();
            UUID other = UUID.Random();
            lock (root.TaskInventory)
            {
                root.TaskInventory[item].PermsGranter = other;
                root.TaskInventory[item].PermsMask = GameControl;
            }

            sitter.StandUp(false, true);

            Assert.That(Item(root, item).PermsMask, Is.EqualTo(GameControl));
            Assert.That(Item(root, item).PermsGranter, Is.EqualTo(other));
        }

        [Test]
        public void SittingAgainAndAskingAgainGrantsItAgain()
        {
            var (sitter, client, root, item) = Seat();
            Ask(root, item, sitter.UUID, "PERMISSION_GAME_CONTROL | PERMISSION_TAKE_CONTROLS");
            sitter.StandUp(false, true);
            Assert.That(Item(root, item).PermsMask, Is.EqualTo(0), "the setup");

            sitter.HandleAgentRequestSit(client, sitter.UUID, root.UUID, Vector3.Zero);
            Ask(root, item, sitter.UUID, "PERMISSION_GAME_CONTROL | PERMISSION_TAKE_CONTROLS");

            Assert.That(client.ScriptQuestions, Is.Empty, "no dialog: it is the seat's again");
            Assert.That(Item(root, item).PermsMask, Is.EqualTo(GameControl | TakeControls));
        }

        [Test]
        public void TheUsualUnsitHandlersAreSilentAfterTheStand()
        {
            var (sitter, _, root, item) = Seat();
            Ask(root, item, sitter.UUID, "PERMISSION_TAKE_CONTROLS | PERMISSION_TRIGGER_ANIMATION");
            sitter.StandUp(false, true);
            Say.Debug.Clear();

            // what a seat script does in changed(CHANGED_LINK) once the avatar is gone
            Run(root, "default { state_entry() { llReleaseControls(); llStopAnimation(\"sit\"); } }", item);

            Assert.That(Say.Debug, Is.Empty, "no error is shouted: the script lets go of what it no longer has and stops the animation it may still stop");
        }

        [Test]
        public void ATakeControlsOnlyScriptReleasingControlsAfterTheStandIsSilentToo()
        {
            var (sitter, _, root, item) = Seat();
            Ask(root, item, sitter.UUID, "PERMISSION_GAME_CONTROL | PERMISSION_TAKE_CONTROLS");
            sitter.StandUp(false, true);
            Say.Debug.Clear();

            Run(root, "default { state_entry() { llReleaseControls(); llStopAnimation(\"sit\"); } }", item);

            Assert.That(Say.Debug, Is.Empty);
        }

        [Test]
        public void AWornObjectDroppedToTheGroundLosesWhatTheWearingGrantedAndKeepsTheAnimationPermission()
        {
            var (wearer, client) = Avatar();
            SceneObjectPart root = new SceneObjectPart(Owner, PrimitiveBaseShape.CreateBox(), new Vector3(100f, 128f, 25f), Quaternion.Identity, Vector3.Zero, false) { Name = "worn", LocalId = (uint)nextLocalId++ };
            root.Shape.State = 6;   // an attachment point
            root.OwnerID = wearer.UUID;
            SceneObjectGroup group = new SceneObjectGroup(root);
            World.AddNewSceneObject(group, false);
            UUID item = UUID.Random();
            root.Inventory.AddInventoryItem(new TaskInventoryItem
            {
                ItemID = item, Name = "script", Type = (int)AssetType.LSLText, InvType = (int)InventoryType.LSL, AssetID = UUID.Random(), PermsGranter = UUID.Zero, PermsMask = 0,
            }, false, false);
            Ask(root, item, wearer.UUID, "PERMISSION_GAME_CONTROL | PERMISSION_TRACK_CAMERA | PERMISSION_TRIGGER_ANIMATION");
            Assert.That(client.ScriptQuestions, Is.Empty, "the setup: the wearer granted it by wearing");
            Assert.That(Item(root, item).PermsMask, Is.EqualTo(GameControl | TrackCamera | TriggerAnimation), "the setup");

            group.DetachToGround();

            Assert.That(Item(root, item).PermsMask, Is.EqualTo(TriggerAnimation), "on the ground it is 'any other object' for the permissions the wearing granted");
            Assert.That(Item(root, item).PermsGranter, Is.EqualTo(wearer.UUID));
        }
    }
}

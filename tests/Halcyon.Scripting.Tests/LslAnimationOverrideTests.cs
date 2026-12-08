using System;
using System.Linq;
using Halcyon.Framework;
using Halcyon.Phlox.VM;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Tests;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// Animation overrides (handoff brief 123 item B9, parity batch S2-5): <c>llSetAnimationOverride</c>, <c>llGetAnimationOverride</c> and <c>llResetAnimationOverride</c>, built to Second Life's wiki. An override
    /// replaces the animation the avatar plays in one of 22 states, for that avatar, until it is reset (or the avatar leaves the grid): detaching the object, a script reset and losing the permission do not undo it, and
    /// the region crossing carries it (<c>AnimationOverrideCrossingTests</c>). The functions need PERMISSION_OVERRIDE_ANIMATIONS (llGetAnimationOverride takes PERMISSION_TRIGGER_ANIMATION as well), which an attachment
    /// worn by the agent is granted on request.
    /// </summary>
    [TestFixture]
    public class LslAnimationOverrideTests : LslGapFixture
    {
        private const int OverrideAnimations = 32768;   // PERMISSION_OVERRIDE_ANIMATIONS
        private const int TriggerAnimation = 16;        // PERMISSION_TRIGGER_ANIMATION
        private const int TakeControls = 4;             // PERMISSION_TAKE_CONTROLS
        private int nextLocalId = 91000;

        /// <summary>Second Life's 22 states, and the name of the animation each plays by default (the wiki's table).</summary>
        private static readonly (string State, string Default)[] States =
        {
            ("Crouching", "crouch"), ("CrouchWalking", "crouchwalk"), ("Falling Down", "falldown"), ("Flying", "fly"), ("FlyingSlow", "flyslow"), ("Hovering", "hover"),
            ("Hovering Down", "hover_down"), ("Hovering Up", "hover_up"), ("Jumping", "jump"), ("Landing", "land"), ("PreJumping", "prejump"), ("Running", "run"), ("Sitting", "sit"),
            ("Sitting on Ground", "sit_ground_constrained"), ("Standing", "stand"), ("Standing Up", "standup"), ("Striding", "stride"), ("Soft Landing", "soft_land"), ("Taking Off", "hover_up"),
            ("Turning Left", "turnleft"), ("Turning Right", "turnright"), ("Walking", "walk"),
        };

        private readonly UUID walkAsset = UUID.Random();
        private readonly UUID otherAsset = UUID.Random();

        [SetUp]
        public void LoadTheTable()
        {
            AnimationTable.Load();
        }

        private sealed class Wearer
        {
            public ScenePresence Presence;
            public MockClientAPI Client;
            public UUID Id => Presence.UUID;
        }

        private Wearer Avatar(bool child = false)
        {
            UUID uuid = UUID.Random();
            var client = new MockClientAPI { AgentId = uuid, Scene = World };
            ScenePresence presence = new ScenePresence(World, 256f, client) { UUID = uuid, LocalId = (uint)nextLocalId++, IsChildAgent = child, Firstname = "Ani", Lastname = "Mate" };
            presence.RegisterToEvents();
            presence.Appearance = new AvatarAppearance(UUID.Zero, null, null, AvatarAppearance.GetDefaultVisualParams());
            presence.AgentInRegion = AgentInRegionFlags.FullyInRegion;   // the animations of an avatar are sent once it is in the region
            World.SceneContents.AddScenePresence(presence);
            return new Wearer { Presence = presence, Client = client };
        }

        /// <summary>
        /// A prim with a script item that holds <paramref name="mask"/> from <paramref name="granter"/>, an animation item "my_walk" (asset <see cref="walkAsset"/>), another "my_other" and a notecard "not_an_anim".
        /// Worn by the granter when <paramref name="worn"/> (an attachment point, the owner the wearer).
        /// </summary>
        private (SceneObjectPart host, UUID item) Granted(UUID granter, int mask = OverrideAnimations, bool worn = true)
        {
            SceneObjectPart host = SceneUtil.RandomSOP("Root", 1);
            host.OwnerID = worn ? granter : Owner;
            World.AddNewSceneObject(new SceneObjectGroup(host), false);
            host.Shape.PCode = (byte)PCode.Prim;
            if (worn)
                host.Shape.State = 6;   // an attachment point
            UUID item = UUID.Random();
            host.Inventory.AddInventoryItem(new TaskInventoryItem
            {
                ItemID = item, Name = "script", Type = (int)AssetType.LSLText, InvType = (int)InventoryType.LSL, AssetID = UUID.Random(), PermsGranter = mask == 0 ? UUID.Zero : granter, PermsMask = mask,
            }, false, false);
            host.Inventory.AddInventoryItem(new TaskInventoryItem { ItemID = UUID.Random(), Name = "my_walk", Type = (int)AssetType.Animation, InvType = (int)InventoryType.Animation, AssetID = walkAsset }, false, false);
            host.Inventory.AddInventoryItem(new TaskInventoryItem { ItemID = UUID.Random(), Name = "my_other", Type = (int)AssetType.Animation, InvType = (int)InventoryType.Animation, AssetID = otherAsset }, false, false);
            host.Inventory.AddInventoryItem(new TaskInventoryItem { ItemID = UUID.Random(), Name = "not_an_anim", Type = (int)AssetType.Notecard, InvType = (int)InventoryType.Notecard, AssetID = UUID.Random() }, false, false);
            return (host, item);
        }

        private Interpreter Do(SceneObjectPart host, UUID item, string globals, string body)
        {
            return Run(host, globals + " default { state_entry() { " + body + " } }", item);
        }

        private static UUID Builtin(string name)
        {
            return AnimationSet.Animations.AnimsUUID[name];
        }

        private static UUID Playing(Wearer w)
        {
            return w.Presence.Animations.DefaultAnimation.AnimID;
        }

        // ---- the names and the permission

        [Test]
        public void TheCallsCompileWithTheirSignatures()
        {
            Assert.That(Compiles("default { state_entry() { string s = llGetAnimationOverride(\"Walking\"); llSetAnimationOverride(\"Walking\", \"walk\"); llResetAnimationOverride(\"ALL\"); } }"), Is.True);
            Assert.That(Compiles("default { state_entry() { llSetAnimationOverride(\"Walking\"); } }"), Is.False, "two arguments");
            Assert.That(Compiles("default { state_entry() { integer i = llSetAnimationOverride(\"Walking\", \"walk\"); } }"), Is.False, "no value");
            Assert.That(Compiles("default { state_entry() { integer i = llGetAnimationOverride(\"Walking\"); } }"), Is.False, "a string");
            Assert.That(Compiles("default { state_entry() { llResetAnimationOverride(); } }"), Is.False, "one argument");
        }

        [Test]
        public void AnAttachmentWornByTheAgentIsGrantedTheOverridePermissionOnRequest()
        {
            Wearer w = Avatar();
            var (host, item) = Granted(w.Id, mask: 0);

            int granted = (int)Do(host, item, "integer p;", "llRequestPermissions(llGetOwner(), PERMISSION_OVERRIDE_ANIMATIONS); p = llGetPermissions();").ScriptState.Globals[0];

            Assert.That(granted, Is.EqualTo(OverrideAnimations), "an attachment's automatic permissions include it, with no dialog");
        }

        [Test]
        public void AnObjectThatIsNotWornIsNotGrantedItAtOnce()
        {
            Wearer w = Avatar();
            var (host, item) = Granted(w.Id, mask: 0, worn: false);

            int granted = (int)Do(host, item, "integer p;", "llRequestPermissions(\"" + w.Id + "\", PERMISSION_OVERRIDE_ANIMATIONS); p = llGetPermissions();").ScriptState.Globals[0];

            Assert.That(granted, Is.Zero, "the avatar is asked, as for any permission that is not automatic");
        }

        [Test]
        public void SettingWithoutThePermissionShoutsAndChangesNothing()
        {
            Wearer w = Avatar();
            var (host, item) = Granted(w.Id, mask: TakeControls);   // another permission only
            w.Presence.TrySetMovementAnimation("WALK");
            UUID before = Playing(w);

            Do(host, item, "", "llSetAnimationOverride(\"Walking\", \"my_walk\");");

            Assert.That(Say.Debug, Has.Count.EqualTo(1));
            Assert.That(Say.Debug[0], Does.Contain("llSetAnimationOverride").And.Contain("PERMISSION_OVERRIDE_ANIMATIONS"));
            Assert.That(Playing(w), Is.EqualTo(before));
            Assert.That(Playing(w), Is.EqualTo(Builtin("WALK")));
        }

        [Test]
        public void ResettingWithoutThePermissionShoutsAndChangesNothing()
        {
            Wearer w = Avatar();
            var (host, item) = Granted(w.Id);
            Do(host, item, "", "llSetAnimationOverride(\"Walking\", \"my_walk\");");
            var (other, otherItem) = Granted(w.Id, mask: TakeControls);
            Say.Debug.Clear();
            w.Presence.TrySetMovementAnimation("WALK");

            Do(other, otherItem, "", "llResetAnimationOverride(\"ALL\");");

            Assert.That(Say.Debug, Has.Count.EqualTo(1));
            Assert.That(Say.Debug[0], Does.Contain("llResetAnimationOverride").And.Contain("PERMISSION_OVERRIDE_ANIMATIONS"));
            Assert.That(Playing(w), Is.EqualTo(walkAsset), "the override stays");
        }

        [Test]
        public void ReadingNeedsEitherTheOverridePermissionOrTheTriggerPermission()
        {
            Wearer w = Avatar();
            var (setter, setItem) = Granted(w.Id);
            Do(setter, setItem, "", "llSetAnimationOverride(\"Walking\", \"my_walk\");");
            var (reader, readItem) = Granted(w.Id, mask: TriggerAnimation);
            var (none, noneItem) = Granted(w.Id, mask: TakeControls);

            string byTrigger = (string)Do(reader, readItem, "string s;", "s = llGetAnimationOverride(\"Walking\");").ScriptState.Globals[0];
            Assert.That(byTrigger, Is.EqualTo("my_walk"));
            Assert.That(Say.Debug, Is.Empty);

            string without = (string)Do(none, noneItem, "string s = \"x\";", "s = llGetAnimationOverride(\"Walking\");").ScriptState.Globals[0];
            Assert.That(without, Is.Empty);
            Assert.That(Say.Debug, Has.Count.EqualTo(1));
            Assert.That(Say.Debug[0], Does.Contain("llGetAnimationOverride").And.Contain("PERMISSION_OVERRIDE_ANIMATIONS"));
        }

        // ---- the states

        [Test]
        public void AStateWithNoOverrideAnswersTheNameOfItsDefaultAnimation()
        {
            Wearer w = Avatar();
            var (host, item) = Granted(w.Id);
            string calls = string.Join(" ", States.Select(s => "r += llGetAnimationOverride(\"" + s.State + "\") + \"|\";"));

            string all = (string)Do(host, item, "string r;", calls).ScriptState.Globals[0];

            Assert.That(all, Is.EqualTo(string.Join("|", States.Select(s => s.Default)) + "|"), "the wiki's table, state by state (Taking Off plays hover_up, Sitting on Ground sit_ground_constrained)");
            Assert.That(Say.Debug, Is.Empty);
        }

        [Test]
        public void AllTwentyTwoStatesAreAcceptedAndAnswerTheAnimationSet()
        {
            Wearer w = Avatar();
            var (host, item) = Granted(w.Id);
            string sets = string.Join(" ", States.Select(s => "llSetAnimationOverride(\"" + s.State + "\", \"my_walk\");"));
            string gets = string.Join(" ", States.Select(s => "r += llGetAnimationOverride(\"" + s.State + "\") + \"|\";"));

            string all = (string)Do(host, item, "string r;", sets + " " + gets).ScriptState.Globals[0];

            Assert.That(States, Has.Length.EqualTo(22));
            Assert.That(all, Is.EqualTo(string.Concat(Enumerable.Repeat("my_walk|", 22))));
            Assert.That(Say.Debug, Is.Empty);
            Assert.That(Delays, Is.Empty, "no forced delay (the wiki: 0.0 s)");
        }

        [Test]
        public void AStateIsReadForgivinglyWhateverItsCaseOrSpacing()
        {
            Wearer w = Avatar();
            var (host, item) = Granted(w.Id);

            string r = (string)Do(host, item, "string r;",
                "llSetAnimationOverride(\"  walking \", \"my_walk\"); llSetAnimationOverride(\"SITTING ON GROUND\", \"my_other\"); llSetAnimationOverride(\"hoveringup\", \"my_walk\");" +
                "r = llGetAnimationOverride(\"Walking\") + \"|\" + llGetAnimationOverride(\"sitting on ground\") + \"|\" + llGetAnimationOverride(\"Hovering Up\");").ScriptState.Globals[0];

            Assert.That(r, Is.EqualTo("my_walk|my_other|my_walk"));
            Assert.That(Say.Debug, Is.Empty);
        }

        [TestCase("CROUCH", "Crouching")]
        [TestCase("CROUCHWALK", "CrouchWalking")]
        [TestCase("FALLDOWN", "Falling Down")]
        [TestCase("FLY", "Flying")]
        [TestCase("FLYSLOW", "FlyingSlow")]
        [TestCase("HOVER", "Hovering")]
        [TestCase("HOVER_DOWN", "Hovering Down")]
        [TestCase("HOVER_UP", "Hovering Up")]
        [TestCase("JUMP", "Jumping")]
        [TestCase("LAND", "Landing")]
        [TestCase("PREJUMP", "PreJumping")]
        [TestCase("RUN", "Running")]
        [TestCase("SIT", "Sitting")]
        [TestCase("SIT_FEMALE", "Sitting")]
        [TestCase("SIT_GENERIC", "Sitting")]
        [TestCase("STAND", "Standing")]
        [TestCase("STAND_1", "Standing")]
        [TestCase("STAND_4", "Standing")]
        [TestCase("STANDUP", "Standing Up")]
        [TestCase("SOFT_LAND", "Soft Landing")]
        [TestCase("WALK", "Walking")]
        [TestCase("FEMALE_WALK", "Walking")]
        public void AnOverrideReplacesWhatTheAvatarPlaysInItsState(string movement, string state)
        {
            Wearer w = Avatar();
            var (host, item) = Granted(w.Id);
            Do(host, item, "", "llSetAnimationOverride(\"" + state + "\", \"my_walk\");");

            w.Presence.TrySetMovementAnimation(movement);

            Assert.That(Playing(w), Is.EqualTo(walkAsset), movement + " is the state " + state);
        }

        [Test]
        public void AnOverrideTouchesOnlyItsOwnState()
        {
            Wearer w = Avatar();
            var (host, item) = Granted(w.Id);
            Do(host, item, "", "llSetAnimationOverride(\"Walking\", \"my_walk\"); llSetAnimationOverride(\"Running\", \"my_other\");");

            w.Presence.TrySetMovementAnimation("STAND");
            Assert.That(Playing(w), Is.EqualTo(Builtin("STAND")));
            w.Presence.TrySetMovementAnimation("RUN");
            Assert.That(Playing(w), Is.EqualTo(otherAsset));
            w.Presence.TrySetMovementAnimation("WALK");
            Assert.That(Playing(w), Is.EqualTo(walkAsset));
            w.Presence.TrySetMovementAnimation("FLY");
            Assert.That(Playing(w), Is.EqualTo(Builtin("FLY")));
        }

        [Test]
        public void TheOverrideTakesEffectAtOnceWhenTheAvatarIsAlreadyInTheState()
        {
            Wearer w = Avatar();
            var (host, item) = Granted(w.Id);
            w.Presence.TrySetMovementAnimation("WALK");
            Assert.That(Playing(w), Is.EqualTo(Builtin("WALK")), "the setup");

            Do(host, item, "", "llSetAnimationOverride(\"Walking\", \"my_walk\");");
            Assert.That(Playing(w), Is.EqualTo(walkAsset));

            var (again, againItem) = Granted(w.Id);
            Do(again, againItem, "", "llResetAnimationOverride(\"Walking\");");
            Assert.That(Playing(w), Is.EqualTo(Builtin("WALK")), "and a reset gives the default back at once");
        }

        [Test]
        public void TheStatesTheRegionNeverEntersAreStoredAndNeverPlayed()
        {
            Wearer w = Avatar();
            var (host, item) = Granted(w.Id);
            Do(host, item, "", "llSetAnimationOverride(\"Taking Off\", \"my_walk\"); llSetAnimationOverride(\"Striding\", \"my_walk\"); llSetAnimationOverride(\"Turning Left\", \"my_walk\"); llSetAnimationOverride(\"Turning Right\", \"my_walk\");");

            foreach (string movement in new[] { "CROUCH", "CROUCHWALK", "FALLDOWN", "FLY", "FLYSLOW", "HOVER", "HOVER_DOWN", "HOVER_UP", "JUMP", "LAND", "PREJUMP", "RUN", "SIT", "STAND", "STANDUP", "SOFT_LAND", "WALK" })
            {
                w.Presence.TrySetMovementAnimation(movement);
                Assert.That(Playing(w), Is.Not.EqualTo(walkAsset), movement + " is none of the four");
            }

            Assert.That(Say.Debug, Is.Empty);
        }

        [Test]
        public void SittingOnTheGroundKeepsItsDefaultAnimationAndAddsTheOverride()
        {
            Wearer w = Avatar();
            var (host, item) = Granted(w.Id);
            w.Presence.TrySetMovementAnimation("SIT_GROUND_CONSTRAINED");
            Do(host, item, "", "llSetAnimationOverride(\"Sitting on Ground\", \"my_walk\");");

            Assert.That(Playing(w), Is.EqualTo(Builtin("SIT_GROUND_CONSTRAINED")), "the wiki: the default plays as well, the viewer needs it");
            Assert.That(w.Presence.GetAnimationArray(), Does.Contain(walkAsset));
            Assert.That(w.Presence.GetAnimationArray(), Does.Contain(Builtin("SIT_GROUND_CONSTRAINED")));

            w.Presence.TrySetMovementAnimation("STAND");
            Assert.That(w.Presence.GetAnimationArray(), Does.Not.Contain(walkAsset), "standing up ends it");
            Assert.That(Playing(w), Is.EqualTo(Builtin("STAND")));
        }

        [Test]
        public void TheOverrideComesBackWhenTheStateIsEnteredAgain()
        {
            Wearer w = Avatar();
            var (host, item) = Granted(w.Id);
            Do(host, item, "", "llSetAnimationOverride(\"Walking\", \"my_walk\");");

            for (int i = 0; i < 3; i++)
            {
                w.Presence.TrySetMovementAnimation("WALK");
                Assert.That(Playing(w), Is.EqualTo(walkAsset));
                w.Presence.TrySetMovementAnimation("STAND");
                Assert.That(Playing(w), Is.EqualTo(Builtin("STAND")));
            }
        }

        // ---- what the other viewers are sent

        [Test]
        public void TheOtherViewersAreSentTheOverridingAnimationInPlaceOfTheDefault()
        {
            Wearer w = Avatar();
            Wearer watcher = Avatar();
            var (host, item) = Granted(w.Id);
            w.Presence.TrySetMovementAnimation("WALK");
            watcher.Client.AnimationsSent.Clear();

            Do(host, item, "", "llSetAnimationOverride(\"Walking\", \"my_walk\");");

            Assert.That(watcher.Client.AnimationsSent, Is.Not.Empty, "a set while in the state is sent at once");
            var last = watcher.Client.AnimationsSent.Last();
            Assert.That(last.Avatar, Is.EqualTo(w.Id));
            Assert.That(last.Animations[0], Is.EqualTo(walkAsset), "the movement animation is the first of the set");
            Assert.That(last.Animations, Does.Not.Contain(Builtin("WALK")));
            Assert.That(last.Objects[0], Is.EqualTo(host.UUID), "with the object that set it, as llStartAnimation's are");

            w.Presence.TrySetMovementAnimation("STAND");
            Assert.That(watcher.Client.AnimationsSent.Last().Animations[0], Is.EqualTo(Builtin("STAND")));
            w.Presence.TrySetMovementAnimation("WALK");
            Assert.That(watcher.Client.AnimationsSent.Last().Animations[0], Is.EqualTo(walkAsset));

            var (again, againItem) = Granted(w.Id);
            Do(again, againItem, "", "llResetAnimationOverride(\"Walking\");");
            Assert.That(watcher.Client.AnimationsSent.Last().Animations[0], Is.EqualTo(Builtin("WALK")), "a reset is sent as well");
        }

        [Test]
        public void AViewerThatArrivesLaterIsSentTheOverridingAnimation()
        {
            Wearer w = Avatar();
            var (host, item) = Granted(w.Id);
            w.Presence.TrySetMovementAnimation("WALK");
            Do(host, item, "", "llSetAnimationOverride(\"Walking\", \"my_walk\");");
            Wearer late = Avatar();

            w.Presence.SendAnimPackToClient(late.Client);

            Assert.That(late.Client.AnimationsSent.Last().Animations[0], Is.EqualTo(walkAsset));
        }

        [Test]
        public void WhatAScriptReadsOfTheAvatarsStateIsTheStateNotTheOverride()
        {
            Wearer w = Avatar();
            var (host, item) = Granted(w.Id);
            w.Presence.TrySetMovementAnimation("WALK");
            Do(host, item, "", "llSetAnimationOverride(\"Walking\", \"my_walk\");");

            Assert.That(w.Presence.Animations.StateAnimationID, Is.EqualTo(Builtin("WALK")), "the state is the built-in's, what the viewers are told is the override's");
            Assert.That(AnimationSet.Animations.AnimStateNames[w.Presence.Animations.StateAnimationID], Is.EqualTo("Walking"), "so llGetAnimation, which reads it, names the state");

            w.Presence.TrySetMovementAnimation("SIT_GROUND_CONSTRAINED");
            Do(host, item, "", "llSetAnimationOverride(\"Sitting on Ground\", \"my_other\");");
            int info = (int)Do(host, item, "integer i;", "i = llGetAgentInfo(\"" + w.Id + "\");").ScriptState.Globals[0];
            Assert.That(info & 0x10, Is.EqualTo(0x10), "the avatar still sits on the ground (AGENT_SITTING)");
        }

        // ---- reset

        [Test]
        public void ResettingOneStateLeavesTheOthers()
        {
            Wearer w = Avatar();
            var (host, item) = Granted(w.Id);

            string r = (string)Do(host, item, "string r;",
                "llSetAnimationOverride(\"Walking\", \"my_walk\"); llSetAnimationOverride(\"Running\", \"my_other\"); llResetAnimationOverride(\"Walking\");" +
                "r = llGetAnimationOverride(\"Walking\") + \"|\" + llGetAnimationOverride(\"Running\");").ScriptState.Globals[0];

            Assert.That(r, Is.EqualTo("walk|my_other"));
            Assert.That(Say.Debug, Is.Empty);
        }

        [TestCase("ALL")]
        [TestCase("all")]
        [TestCase(" All ")]
        public void ResettingAllClearsEveryState(string all)
        {
            Wearer w = Avatar();
            var (host, item) = Granted(w.Id);
            w.Presence.TrySetMovementAnimation("WALK");

            string r = (string)Do(host, item, "string r;",
                "llSetAnimationOverride(\"Walking\", \"my_walk\"); llSetAnimationOverride(\"Running\", \"my_other\"); llSetAnimationOverride(\"Taking Off\", \"my_other\"); llResetAnimationOverride(\"" + all + "\");" +
                "r = llGetAnimationOverride(\"Walking\") + \"|\" + llGetAnimationOverride(\"Running\") + \"|\" + llGetAnimationOverride(\"Taking Off\");").ScriptState.Globals[0];

            Assert.That(r, Is.EqualTo("walk|run|hover_up"));
            Assert.That(Playing(w), Is.EqualTo(Builtin("WALK")), "and what the avatar plays now is the default again");
            Assert.That(Say.Debug, Is.Empty);
        }

        [Test]
        public void ResettingAStateThatWasNeverSetIsHarmless()
        {
            Wearer w = Avatar();
            var (host, item) = Granted(w.Id);

            Do(host, item, "", "llResetAnimationOverride(\"Walking\"); llResetAnimationOverride(\"ALL\");");

            Assert.That(Say.Debug, Is.Empty);
        }

        // ---- bad input

        [Test]
        public void AStateThatDoesNotExistShoutsAndChangesNothing()
        {
            Wearer w = Avatar();
            var (host, item) = Granted(w.Id);
            w.Presence.TrySetMovementAnimation("WALK");

            string got = (string)Do(host, item, "string r = \"x\";",
                "llSetAnimationOverride(\"Moonwalking\", \"my_walk\"); llResetAnimationOverride(\"Moonwalking\"); r = llGetAnimationOverride(\"Moonwalking\");").ScriptState.Globals[0];

            Assert.That(got, Is.Empty, "the read answers the empty string");
            Assert.That(Say.Debug, Has.Count.EqualTo(3));
            Assert.That(Say.Debug[0], Does.Contain("llSetAnimationOverride").And.Contain("Moonwalking"));
            Assert.That(Say.Debug[1], Does.Contain("llResetAnimationOverride").And.Contain("Moonwalking"));
            Assert.That(Say.Debug[2], Does.Contain("llGetAnimationOverride").And.Contain("Moonwalking"));
            Assert.That(Playing(w), Is.EqualTo(Builtin("WALK")));
        }

        [Test]
        public void AnAnimationThatIsNotInTheInventoryShoutsAndChangesNothing()
        {
            Wearer w = Avatar();
            var (host, item) = Granted(w.Id);
            w.Presence.TrySetMovementAnimation("WALK");

            string r = (string)Do(host, item, "string r;", "llSetAnimationOverride(\"Walking\", \"no_such_animation\"); r = llGetAnimationOverride(\"Walking\");").ScriptState.Globals[0];

            Assert.That(r, Is.EqualTo("walk"), "nothing was set");
            Assert.That(Say.Debug, Has.Count.EqualTo(1));
            Assert.That(Say.Debug[0], Does.Contain("llSetAnimationOverride").And.Contain("no_such_animation"));
            Assert.That(Playing(w), Is.EqualTo(Builtin("WALK")));
        }

        [Test]
        public void AnItemThatIsNotAnAnimationShoutsAndChangesNothing()
        {
            Wearer w = Avatar();
            var (host, item) = Granted(w.Id);

            Do(host, item, "", "llSetAnimationOverride(\"Walking\", \"not_an_anim\");");

            Assert.That(Say.Debug, Has.Count.EqualTo(1));
            Assert.That(Say.Debug[0], Does.Contain("not_an_anim"));
            w.Presence.TrySetMovementAnimation("WALK");
            Assert.That(Playing(w), Is.EqualTo(Builtin("WALK")));
        }

        [Test]
        public void AnAnimationCannotBeNamedByItsAssetKey()
        {
            Wearer w = Avatar();
            var (host, item) = Granted(w.Id);

            Do(host, item, "", "llSetAnimationOverride(\"Walking\", \"" + walkAsset + "\");");

            Assert.That(Say.Debug, Has.Count.EqualTo(1), "as for llStartAnimation, an animation is named, never taken by key: a key could name any animation asset on the grid");
            w.Presence.TrySetMovementAnimation("WALK");
            Assert.That(Playing(w), Is.EqualTo(Builtin("WALK")));
        }

        [Test]
        public void ABuiltInAnimationIsNamedByItsName()
        {
            Wearer w = Avatar();
            var (host, item) = Granted(w.Id);

            Do(host, item, "", "llSetAnimationOverride(\"Walking\", \"DANCE1\"); llSetAnimationOverride(\"Standing\", \"express_laugh\");");

            Assert.That(Say.Debug, Is.Empty);
            w.Presence.TrySetMovementAnimation("WALK");
            Assert.That(Playing(w), Is.EqualTo(Builtin("DANCE1")));
            w.Presence.TrySetMovementAnimation("STAND");
            Assert.That(Playing(w), Is.EqualTo(Builtin("EXPRESS_LAUGH")));
        }

        [Test]
        public void ANameThatIsInTheInventoryWinsOverABuiltInOne()
        {
            Wearer w = Avatar();
            var (host, item) = Granted(w.Id);
            host.Inventory.AddInventoryItem(new TaskInventoryItem { ItemID = UUID.Random(), Name = "dance1", Type = (int)AssetType.Animation, InvType = (int)InventoryType.Animation, AssetID = otherAsset }, false, false);

            Do(host, item, "", "llSetAnimationOverride(\"Walking\", \"dance1\");");

            w.Presence.TrySetMovementAnimation("WALK");
            Assert.That(Playing(w), Is.EqualTo(otherAsset));
        }

        [Test]
        public void AnAgentThatIsNotInTheRegionShoutsAndChangesNothing()
        {
            var (host, item) = Granted(UUID.Random(), worn: false);   // the permission came from an agent who has left

            string r = (string)Do(host, item, "string r = \"x\";", "llSetAnimationOverride(\"Walking\", \"my_walk\"); llResetAnimationOverride(\"ALL\"); r = llGetAnimationOverride(\"Walking\");").ScriptState.Globals[0];

            Assert.That(r, Is.Empty);
            Assert.That(Say.Debug, Has.Count.EqualTo(3));
            Assert.That(Say.Debug, Has.All.Contain("not in this region"));
        }

        [Test]
        public void AChildAgentIsNotOverridden()
        {
            Wearer child = Avatar(child: true);
            var (host, item) = Granted(child.Id, worn: false);

            Do(host, item, "", "llSetAnimationOverride(\"Walking\", \"my_walk\");");

            Assert.That(Say.Debug, Has.Count.EqualTo(1));
            Assert.That(Say.Debug[0], Does.Contain("not in this region"));
        }

        // ---- how long it lasts

        [Test]
        public void DetachingTheObjectLeavesTheOverrideInPlace()
        {
            Wearer w = Avatar();
            var (host, item) = Granted(w.Id);
            Do(host, item, "", "llSetAnimationOverride(\"Walking\", \"my_walk\");");

            host.Shape.State = 0;   // taken off
            w.Presence.TrySetMovementAnimation("WALK");
            Assert.That(Playing(w), Is.EqualTo(walkAsset), "Second Life's wiki: overrides survive the detach");

            var (reader, readItem) = Granted(w.Id, mask: TriggerAnimation);
            Assert.That(Do(reader, readItem, "string s;", "s = llGetAnimationOverride(\"Walking\");").ScriptState.Globals[0], Is.EqualTo("my_walk"));
        }

        [Test]
        public void LosingThePermissionLeavesTheOverrideInPlace()
        {
            Wearer w = Avatar();
            var (host, item) = Granted(w.Id);
            Do(host, item, "", "llSetAnimationOverride(\"Walking\", \"my_walk\");");

            Do(host, item, "", "llRequestPermissions(NULL_KEY, 0);");   // the script lets the permission go

            w.Presence.TrySetMovementAnimation("WALK");
            Assert.That(Playing(w), Is.EqualTo(walkAsset), "the wiki: losing the permission does not revert the animations");
        }

        [Test]
        public void TheOverrideIsTheAvatarsAndAnyScriptWithThePermissionMayChangeIt()
        {
            Wearer w = Avatar();
            var (first, firstItem) = Granted(w.Id);
            var (second, secondItem) = Granted(w.Id);
            Do(first, firstItem, "", "llSetAnimationOverride(\"Walking\", \"my_walk\");");

            string seenBySecond = (string)Do(second, secondItem, "string s;", "s = llGetAnimationOverride(\"Walking\"); llSetAnimationOverride(\"Walking\", \"my_other\");").ScriptState.Globals[0];

            Assert.That(seenBySecond, Is.EqualTo("my_walk"));
            w.Presence.TrySetMovementAnimation("WALK");
            Assert.That(Playing(w), Is.EqualTo(otherAsset), "the last writer wins");
            Do(first, firstItem, "", "llResetAnimationOverride(\"ALL\");");
            w.Presence.TrySetMovementAnimation("STAND");
            w.Presence.TrySetMovementAnimation("WALK");
            Assert.That(Playing(w), Is.EqualTo(Builtin("WALK")), "and the first one's reset clears what the second set");
        }

        [Test]
        public void OneAvatarsOverridesAreNotAnotherAvatars()
        {
            Wearer a = Avatar();
            Wearer b = Avatar();
            var (host, item) = Granted(a.Id);

            Do(host, item, "", "llSetAnimationOverride(\"Walking\", \"my_walk\");");

            a.Presence.TrySetMovementAnimation("WALK");
            b.Presence.TrySetMovementAnimation("WALK");
            Assert.That(Playing(a), Is.EqualTo(walkAsset));
            Assert.That(Playing(b), Is.EqualTo(Builtin("WALK")));
        }
    }
}

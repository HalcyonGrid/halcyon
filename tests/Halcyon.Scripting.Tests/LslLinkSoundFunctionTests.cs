using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Framework;
using Halcyon.Phlox.Types;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// The link sound functions of handoff brief 105 batch S1-1 (<c>llLinkPlaySound</c>, <c>llLinkStopSound</c>, <c>llLinkSetSoundQueueing</c>, <c>llLinkSetSoundRadius</c>,
    /// <c>llLinkAdjustSoundVolume</c>), the four sound functions that used to shout "not implemented" (<c>llLoopSoundMaster</c>, <c>llLoopSoundSlave</c>, <c>llPlaySoundSlave</c>,
    /// <c>llTriggerSoundLimited</c>), the <c>SOUND_*</c> constants and <c>PRIM_COLLISION_SOUND</c>, through the real compiler and VM on the three-prim kit (the script runs in the root,
    /// link 1; the children are links 2 and 3), against a sound module that records what a viewer would be sent.
    /// </summary>
    [TestFixture]
    public class LslLinkSoundFunctionTests : LslLinksetFixture
    {
        private sealed class Recorder : ISoundModule
        {
            public readonly List<(UUID Sound, UUID Object, float Gain, byte Flags)> Attached = new List<(UUID, UUID, float, byte)>();
            public readonly List<(UUID Sound, UUID Object, UUID Parent, float Gain, Vector3 At)> Triggered = new List<(UUID, UUID, UUID, float, Vector3)>();
            public readonly List<(UUID Sound, UUID Object, float Gain, Vector3 A, Vector3 B)> Limited = new List<(UUID, UUID, float, Vector3, Vector3)>();

            public void PlayAttachedSound(UUID soundID, UUID ownerID, UUID objectID, float gain, Vector3 position, byte flags) { Attached.Add((soundID, objectID, gain, flags)); }
            public void TriggerSound(UUID soundId, UUID ownerID, UUID objectID, UUID parentID, float gain, Vector3 position, ulong handle) { Triggered.Add((soundId, objectID, parentID, gain, position)); }
            public void TriggerSoundLimited(UUID soundId, UUID ownerID, UUID objectID, UUID parentID, float gain, Vector3 position, ulong handle, Vector3 cornerA, Vector3 cornerB) { Limited.Add((soundId, objectID, gain, cornerA, cornerB)); }
        }

        private Recorder heard;
        private SceneObjectPart[] kit;
        private SceneObjectPart root => kit[0];
        private UUID boom;      // the asset of the sound "boom" in the root's inventory
        private int nextLocalId = 70000;

        [SetUp]
        public void SetUpSounds()
        {
            heard = new Recorder();
            World.RegisterModuleInterface<ISoundModule>(heard);
            SceneObjectPart[] made = Kit(false);
            kit = new[] { made[0], made[0].ParentGroup.GetLinkNumPart(2), made[0].ParentGroup.GetLinkNumPart(3) };   // in link order: the kit is not made in it
            boom = UUID.Random();
            root.Inventory.AddInventoryItem(new TaskInventoryItem
            {
                ItemID = UUID.Random(), Name = "boom", Type = (int)AssetType.Sound, InvType = (int)InventoryType.Sound, AssetID = boom,
                BasePermissions = (uint)PermissionMask.All, CurrentPermissions = (uint)PermissionMask.All,
            }, false, false);
            root.Inventory.AddInventoryItem(new TaskInventoryItem
            {
                ItemID = UUID.Random(), Name = "a note", Type = (int)AssetType.Notecard, InvType = (int)InventoryType.Notecard, AssetID = UUID.Random(),
                BasePermissions = (uint)PermissionMask.All, CurrentPermissions = (uint)PermissionMask.All,
            }, false, false);
        }

        private void Say_(string body)
        {
            Run(root, "default { state_entry() { " + body + " } }");
        }

        private MockClientAPI Ear()
        {
            UUID id = UUID.Random();
            MockClientAPI client = new MockClientAPI { AgentId = id, Scene = World };
            World.SceneContents.AddScenePresence(new ScenePresence(World, 256f, client) { UUID = id, LocalId = (uint)nextLocalId++, IsChildAgent = false });
            return client;
        }

        // ---- the names, the signatures, the delays

        [Test]
        public void TheCallsCompileWithTheirSignaturesAndTheBatchsNamesAreInTheTable()
        {
            Assert.That(Compiles("default { state_entry() { llLinkPlaySound(1, \"s\", 1.0, 0); llLinkStopSound(1); llLinkSetSoundQueueing(1, TRUE); llLinkSetSoundRadius(1, 5.0); llLinkAdjustSoundVolume(1, 0.5); " +
                "llLoopSoundMaster(\"s\", 1.0); llLoopSoundSlave(\"s\", 1.0); llPlaySoundSlave(\"s\", 1.0); llTriggerSoundLimited(\"s\", 1.0, <1,1,1>, <0,0,0>); } }"), Is.True);
            Assert.That(Compiles("default { state_entry() { llLinkPlaySound(1, \"s\", 1.0); } }"), Is.False, "the flags are not optional");
            Assert.That(Compiles("default { state_entry() { llLinkPlaySound(\"1\", \"s\", 1.0, 0); } }"), Is.False, "the link is an integer");
            Assert.That(Compiles("default { state_entry() { llLinkStopSound(); } }"), Is.False, "the link is needed");
            Assert.That(Compiles("default { state_entry() { llTriggerSoundLimited(\"s\", 1.0, <1,1,1>); } }"), Is.False, "two corners");
            Assert.That(Compiles("default { state_entry() { integer i = llLoopSoundMaster(\"s\", 1.0); } }"), Is.False, "no return value");
        }

        [Test]
        public void TheConstantsHaveSecondLifesValues()
        {
            object[] g = Run(root, "integer a; integer b; integer c; integer d; integer e; default { state_entry() { a = SOUND_PLAY; b = SOUND_LOOP; c = SOUND_TRIGGER; d = SOUND_SYNC; e = PRIM_COLLISION_SOUND; } }").ScriptState.Globals;

            Assert.That(g, Is.EqualTo(new object[] { 0, 1, 2, 4, 53 }));
        }

        [Test]
        public void OnlyTheVolumeAdjustmentSleepsAndItSleepsATenthOfASecond()
        {
            Say_("llLinkPlaySound(1, \"boom\", 1.0, 0); llLinkStopSound(1); llLinkSetSoundQueueing(1, 1); llLinkSetSoundRadius(1, 5.0); llLoopSoundMaster(\"boom\", 1.0); llLoopSoundSlave(\"boom\", 1.0); " +
                "llPlaySoundSlave(\"boom\", 1.0); llTriggerSoundLimited(\"boom\", 1.0, <1,1,1>, <0,0,0>);");
            Assert.That(Delays, Is.Empty, "the wiki lists no forced delay for these");

            Say_("llLinkAdjustSoundVolume(1, 0.5);");
            Assert.That(Delays, Has.Count.EqualTo(1));
            Assert.That(Delays[0], Is.InRange(50, 200), "0.1 seconds, as llAdjustSoundVolume");
        }

        // ---- llLinkPlaySound

        [Test]
        public void LinkSetPlaysTheSoundOnceOnEveryPrimWithTheVolume()
        {
            Say_("llLinkPlaySound(LINK_SET, \"boom\", 0.5, SOUND_PLAY);");

            Assert.That(heard.Attached.Select(a => a.Object), Is.EquivalentTo(kit.Select(p => p.UUID)));
            Assert.That(heard.Attached.Select(a => a.Sound), Is.All.EqualTo(boom));
            Assert.That(heard.Attached.Select(a => a.Gain), Is.All.EqualTo(0.5f));
            Assert.That(heard.Attached.Select(a => a.Flags), Is.All.EqualTo((byte)SoundFlags.None));
            Assert.That(heard.Triggered, Is.Empty);
            Assert.That(kit.Select(p => p.Sound), Is.All.EqualTo(UUID.Zero), "a sound that plays once is not kept");
        }

        [Test]
        public void ALinkNumberPlaysOnThatPrimOnly()
        {
            Say_("llLinkPlaySound(3, \"boom\", 1.0, SOUND_PLAY);");

            Assert.That(heard.Attached.Select(a => a.Object), Is.EqualTo(new[] { kit[2].UUID }));
        }

        [Test]
        public void TheLinkConstantsPickTheirPrims()
        {
            Say_("llLinkPlaySound(LINK_ROOT, \"boom\", 1.0, 0);");
            Assert.That(heard.Attached.Select(a => a.Object), Is.EqualTo(new[] { root.UUID }));

            heard.Attached.Clear();
            Say_("llLinkPlaySound(LINK_ALL_OTHERS, \"boom\", 1.0, 0);");
            Assert.That(heard.Attached.Select(a => a.Object), Is.EquivalentTo(new[] { kit[1].UUID, kit[2].UUID }), "the script's prim is left out");

            heard.Attached.Clear();
            Say_("llLinkPlaySound(LINK_ALL_CHILDREN, \"boom\", 1.0, 0);");
            Assert.That(heard.Attached.Select(a => a.Object), Is.EquivalentTo(new[] { kit[1].UUID, kit[2].UUID }));

            heard.Attached.Clear();
            Say_("llLinkPlaySound(LINK_THIS, \"boom\", 1.0, 0);");
            Assert.That(heard.Attached.Select(a => a.Object), Is.EqualTo(new[] { root.UUID }));
        }

        [Test]
        public void LinkZeroIsTheRootAsInEveryLinkFunction()
        {
            Say_("llLinkPlaySound(0, \"boom\", 1.0, 0);");

            Assert.That(heard.Attached.Select(a => a.Object), Is.EqualTo(new[] { root.UUID }));
        }

        [Test]
        public void ALinkNumberThatIsNoPrimDoesNothingAndSaysNothing()
        {
            Say_("llLinkPlaySound(99, \"boom\", 1.0, 0); llLinkStopSound(99); llLinkSetSoundQueueing(99, TRUE); llLinkSetSoundRadius(99, 4.0); llLinkPlaySound(-9, \"boom\", 1.0, 0);");

            Assert.That(heard.Attached, Is.Empty);
            Assert.That(Say.Debug, Is.Empty);
            Assert.That(kit.Select(p => p.SoundRadius), Is.All.EqualTo(20f));
        }

        [Test]
        public void TheLoopFlagLoopsAndTheSoundIsKeptOnThatPrim()
        {
            Say_("llLinkPlaySound(2, \"boom\", 0.75, SOUND_LOOP);");

            Assert.That(heard.Attached, Has.Count.EqualTo(1));
            Assert.That(heard.Attached[0].Flags, Is.EqualTo((byte)SoundFlags.Loop));
            Assert.That(kit[1].Sound, Is.EqualTo(boom));
            Assert.That(kit[1].SoundGain, Is.EqualTo(0.75f));
            Assert.That(root.Sound, Is.EqualTo(UUID.Zero));
        }

        [Test]
        public void TheTriggerFlagPlaysAtThePrimsPlaceUnattachedAndOverridesTheOthers()
        {
            Say_("llLinkPlaySound(2, \"boom\", 0.5, SOUND_TRIGGER | SOUND_LOOP | SOUND_SYNC);");

            Assert.That(heard.Attached, Is.Empty, "triggered, not attached");
            Assert.That(heard.Triggered, Has.Count.EqualTo(1));
            Assert.That(heard.Triggered[0].Object, Is.EqualTo(kit[1].UUID));
            Assert.That(heard.Triggered[0].Parent, Is.EqualTo(root.UUID), "a child prim's sound names the root as its parent");
            Assert.That(heard.Triggered[0].At, Is.EqualTo(kit[1].AbsolutePosition));
            Assert.That(heard.Triggered[0].Gain, Is.EqualTo(0.5f));
            Assert.That(kit[1].Sound, Is.EqualTo(UUID.Zero), "the loop flag was overridden");
        }

        [Test]
        public void ARootPrimsTriggeredSoundHasNoParent()
        {
            Say_("llLinkPlaySound(LINK_ROOT, \"boom\", 1.0, SOUND_TRIGGER);");

            Assert.That(heard.Triggered[0].Parent, Is.EqualTo(UUID.Zero), "a null key for the root prim, as llTriggerSound does");
        }

        [Test]
        public void TheSyncFlagMakesTheSoundASlave()
        {
            Say_("llLinkPlaySound(2, \"boom\", 1.0, SOUND_SYNC); llLinkPlaySound(3, \"boom\", 1.0, SOUND_LOOP | SOUND_SYNC);");

            Assert.That(heard.Attached[0].Flags, Is.EqualTo((byte)SoundFlags.SyncSlave));
            Assert.That(heard.Attached[1].Flags, Is.EqualTo((byte)(SoundFlags.Loop | SoundFlags.SyncSlave)));
        }

        [Test]
        public void TheVolumeIsHeldBetweenZeroAndOne()
        {
            Say_("llLinkPlaySound(1, \"boom\", 7.5, 0); llLinkPlaySound(1, \"boom\", -2.0, 0);");

            Assert.That(heard.Attached.Select(a => a.Gain), Is.EqualTo(new[] { 1f, 0f }));
        }

        [Test]
        public void ASoundIsFoundInTheScriptsOwnPrimNotInTheTargets()
        {
            // the sound is in the root; the script runs in the root, the target is a child with an empty inventory
            Say_("llLinkPlaySound(3, \"boom\", 1.0, 0);");

            Assert.That(heard.Attached[0].Sound, Is.EqualTo(boom));
            Assert.That(heard.Attached[0].Object, Is.EqualTo(kit[2].UUID));
        }

        [Test]
        public void ASoundKeyPlaysWithoutBeingInInventory()
        {
            UUID other = UUID.Random();
            Say_("llLinkPlaySound(2, \"" + other + "\", 1.0, 0);");

            Assert.That(heard.Attached[0].Sound, Is.EqualTo(other));
            Assert.That(Say.Debug, Is.Empty);
        }

        [Test]
        public void AnInventoryNameWinsOverAKeyAndOnlyASoundCountsAsOne()
        {
            UUID decoy = UUID.Random();
            root.Inventory.AddInventoryItem(new TaskInventoryItem
            {
                ItemID = UUID.Random(), Name = decoy.ToString(), Type = (int)AssetType.Sound, InvType = (int)InventoryType.Sound, AssetID = boom,
                BasePermissions = (uint)PermissionMask.All, CurrentPermissions = (uint)PermissionMask.All,
            }, false, false);
            Say_("llLinkPlaySound(1, \"" + decoy + "\", 1.0, 0);");
            Assert.That(heard.Attached[0].Sound, Is.EqualTo(boom), "an item named like a key does not hide behind the key");

            heard.Attached.Clear();
            Say_("llLinkPlaySound(1, \"a note\", 1.0, 0);");
            Assert.That(heard.Attached, Is.Empty, "a notecard is no sound");
            Assert.That(Say.Debug, Has.Count.EqualTo(1));
        }

        [TestCase("no such sound")]
        [TestCase("")]
        public void ASoundThatIsNeitherInInventoryNorAKeyIsAnErrorOnTheDebugChannelAndPlaysNothing(string name)
        {
            Say_("llLinkPlaySound(LINK_SET, \"" + name + "\", 1.0, 0);");

            Assert.That(heard.Attached, Is.Empty);
            Assert.That(heard.Triggered, Is.Empty);
            Assert.That(Say.Debug, Has.Count.EqualTo(1), "one shout for the call, not one per prim");
        }

        // ---- llLinkStopSound

        [Test]
        public void StoppingAPrimStopsItsLoopAndLeavesTheOthers()
        {
            Say_("llLinkPlaySound(LINK_SET, \"boom\", 1.0, SOUND_LOOP);");
            heard.Attached.Clear();

            Say_("llLinkStopSound(2);");

            Assert.That(heard.Attached, Has.Count.EqualTo(1));
            Assert.That(heard.Attached[0].Object, Is.EqualTo(kit[1].UUID));
            Assert.That(heard.Attached[0].Flags & (byte)SoundFlags.Stop, Is.EqualTo((byte)SoundFlags.Stop));
            Assert.That(kit[1].Sound, Is.EqualTo(UUID.Zero));
            Assert.That(root.Sound, Is.EqualTo(boom));
            Assert.That(kit[2].Sound, Is.EqualTo(boom));
        }

        [Test]
        public void StoppingTheWholeSetStopsEveryPrim()
        {
            Say_("llLinkPlaySound(LINK_SET, \"boom\", 1.0, SOUND_LOOP); llLinkStopSound(LINK_SET);");

            Assert.That(kit.Select(p => p.Sound), Is.All.EqualTo(UUID.Zero));
            Assert.That(heard.Attached.Count(a => (a.Flags & (byte)SoundFlags.Stop) != 0), Is.EqualTo(3));
        }

        // ---- llLinkSetSoundQueueing

        [Test]
        public void QueueingIsSetOnTheLinkedPrimAndSurvivesAnotherSound()
        {
            Say_("llLinkSetSoundQueueing(2, TRUE);");
            Assert.That(kit[1].SoundOptions & (byte)SoundFlags.Queue, Is.EqualTo((byte)SoundFlags.Queue));
            Assert.That(root.SoundOptions & (byte)SoundFlags.Queue, Is.EqualTo(0), "only the linked prim");

            Say_("llLinkPlaySound(2, \"boom\", 1.0, 0);");
            Assert.That(heard.Attached.Last().Flags & (byte)SoundFlags.Queue, Is.EqualTo((byte)SoundFlags.Queue), "the viewer is told the prim queues");

            Say_("llLinkSetSoundQueueing(2, FALSE);");
            Assert.That(kit[1].SoundOptions & (byte)SoundFlags.Queue, Is.EqualTo(0));
        }

        [Test]
        public void QueueingAnyNonZeroValueTurnsItOnAsInLlSetSoundQueueing()
        {
            Say_("llLinkSetSoundQueueing(LINK_SET, 5);");

            Assert.That(kit.Select(p => p.SoundOptions & (byte)SoundFlags.Queue), Is.All.EqualTo((int)SoundFlags.Queue));
        }

        // ---- llLinkSetSoundRadius

        [Test]
        public void TheRadiusIsSetOnTheLinkedPrimsAndOnNoOther()
        {
            Say_("llLinkSetSoundRadius(LINK_ALL_CHILDREN, 5.5);");

            Assert.That(kit.Select(p => p.SoundRadius), Is.EqualTo(new[] { 20f, 5.5f, 5.5f }));
        }

        [Test]
        public void ARadiusOfZeroIsKeptAsAskedItSwitchesTheCutoffOff()
        {
            Say_("llLinkSetSoundRadius(2, 0.0);");

            Assert.That(kit[1].SoundRadius, Is.EqualTo(0f));
        }

        // ---- llLinkAdjustSoundVolume

        [Test]
        public void TheVolumeOfThePlayingSoundIsChangedOnTheLinkedPrims()
        {
            MockClientAPI ear = Ear();

            Say_("llLinkAdjustSoundVolume(LINK_ALL_CHILDREN, 0.25);");

            Assert.That(ear.SoundGainChanges.Select(c => c.ObjectId), Is.EquivalentTo(new[] { kit[1].UUID, kit[2].UUID }));
            Assert.That(ear.SoundGainChanges.Select(c => c.Gain), Is.All.EqualTo(0.25f));
        }

        [Test]
        public void TheVolumeAdjustmentIsHeldBetweenZeroAndOne()
        {
            MockClientAPI ear = Ear();

            Say_("llLinkAdjustSoundVolume(1, 3.0); llLinkAdjustSoundVolume(1, -1.0);");

            Assert.That(ear.SoundGainChanges.Select(c => c.Gain), Is.EqualTo(new[] { 1f, 0f }));
        }

        // ---- the master and the slaves

        [Test]
        public void AMasterLoopsAndIsKeptWithItsSyncFlag()
        {
            Say_("llLoopSoundMaster(\"boom\", 0.5);");

            Assert.That(heard.Attached, Has.Count.EqualTo(1));
            Assert.That(heard.Attached[0].Object, Is.EqualTo(root.UUID), "the script's own prim");
            Assert.That(heard.Attached[0].Flags, Is.EqualTo((byte)(SoundFlags.Loop | SoundFlags.SyncMaster)));
            Assert.That(heard.Attached[0].Gain, Is.EqualTo(0.5f));
            Assert.That(root.Sound, Is.EqualTo(boom));
            Assert.That(root.SoundOptions, Is.EqualTo((byte)(SoundFlags.Loop | SoundFlags.SyncMaster)));
        }

        [Test]
        public void ASlaveLoopsSyncedToTheMasterAndOnePlayedOnceIsNotKept()
        {
            Say_("llLoopSoundSlave(\"boom\", 1.0);");
            Assert.That(heard.Attached.Last().Flags, Is.EqualTo((byte)(SoundFlags.Loop | SoundFlags.SyncSlave)));
            Assert.That(root.Sound, Is.EqualTo(boom));

            Say_("llPlaySoundSlave(\"boom\", 1.0);");
            Assert.That(heard.Attached.Last().Flags, Is.EqualTo((byte)SoundFlags.SyncSlave));
            Assert.That(root.Sound, Is.EqualTo(UUID.Zero), "the one-shot replaced the loop");
        }

        [Test]
        public void ASlaveInTheSamePrimAsTheMasterReplacesIt()
        {
            // one sound at a time per prim: the wiki's caution is the rule here too
            Say_("llLoopSoundMaster(\"boom\", 1.0); llLoopSoundSlave(\"boom\", 1.0);");

            Assert.That(root.SoundOptions, Is.EqualTo((byte)(SoundFlags.Loop | SoundFlags.SyncSlave)));
        }

        [Test]
        public void TheMasterAndTheSlavesShoutWhenTheSoundIsNotFound()
        {
            Say_("llLoopSoundMaster(\"nope\", 1.0); llLoopSoundSlave(\"nope\", 1.0); llPlaySoundSlave(\"nope\", 1.0);");

            Assert.That(heard.Attached, Is.Empty);
            Assert.That(Say.Debug, Has.Count.EqualTo(3));
        }

        [Test]
        public void TheMasterAndTheSlavesDoNotShoutNotImplementedAnyMore()
        {
            Say_("llLoopSoundMaster(\"boom\", 1.0); llLoopSoundSlave(\"boom\", 1.0); llPlaySoundSlave(\"boom\", 1.0); llTriggerSoundLimited(\"boom\", 1.0, <1,1,1>, <0,0,0>);");

            Assert.That(Say.Debug.Where(m => m.Contains("not implemented")), Is.Empty);
        }

        // ---- llTriggerSoundLimited

        [Test]
        public void ALimitedTriggerAsksTheModuleForTheBoxAtThePrimsPlace()
        {
            Say_("llTriggerSoundLimited(\"boom\", 0.5, <110.0, 120.0, 40.0>, <100.0, 100.0, 30.0>);");

            Assert.That(heard.Limited, Has.Count.EqualTo(1));
            Assert.That(heard.Limited[0].Sound, Is.EqualTo(boom));
            Assert.That(heard.Limited[0].Object, Is.EqualTo(root.UUID));
            Assert.That(heard.Limited[0].Gain, Is.EqualTo(0.5f));
            Assert.That(heard.Limited[0].A, Is.EqualTo(new Vector3(110, 120, 40)));
            Assert.That(heard.Limited[0].B, Is.EqualTo(new Vector3(100, 100, 30)));
            Assert.That(heard.Triggered, Is.Empty, "not heard by everyone");
        }

        [Test]
        public void ALimitedTriggerHoldsTheVolumeAndTakesAKeyButNotAMissingSound()
        {
            UUID other = UUID.Random();
            Say_("llTriggerSoundLimited(\"" + other + "\", 9.0, <1,1,1>, <0,0,0>); llTriggerSoundLimited(\"nope\", 1.0, <1,1,1>, <0,0,0>);");

            Assert.That(heard.Limited, Has.Count.EqualTo(1));
            Assert.That(heard.Limited[0].Sound, Is.EqualTo(other));
            Assert.That(heard.Limited[0].Gain, Is.EqualTo(1f));
            Assert.That(Say.Debug, Has.Count.EqualTo(1));
        }

        // ---- PRIM_COLLISION_SOUND

        [Test]
        public void TheCollisionSoundRuleSetsTheSoundAndTheVolumeOfEachLinkedPrim()
        {
            Say_("llSetLinkPrimitiveParamsFast(LINK_SET, [PRIM_COLLISION_SOUND, \"boom\", 0.4]);");

            foreach (SceneObjectPart part in kit)
            {
                Assert.That(part.CollisionSound, Is.EqualTo(boom));
                Assert.That(part.CollisionSoundVolume, Is.EqualTo(0.4f));
            }
        }

        [Test]
        public void TheCollisionSoundRuleFollowsALinkTargetAndTakesAKey()
        {
            UUID other = UUID.Random();
            Say_("llSetPrimitiveParams([PRIM_LINK_TARGET, 3, PRIM_COLLISION_SOUND, \"" + other + "\", 1.0, PRIM_LINK_TARGET, 2, PRIM_COLLISION_SOUND, \"boom\", 0.5]);");

            Assert.That(kit[2].CollisionSound, Is.EqualTo(other));
            Assert.That(kit[1].CollisionSound, Is.EqualTo(boom));
            Assert.That(root.CollisionSound, Is.EqualTo(UUID.Zero));
        }

        [Test]
        public void TheCollisionSoundIsReadBackAsAKeyAndAFloatPrimByPrim()
        {
            Say_("llSetLinkPrimitiveParamsFast(2, [PRIM_COLLISION_SOUND, \"boom\", 0.4]);");

            object[] g = Run(root, "list a; list b; default { state_entry() { a = llGetLinkPrimitiveParams(2, [PRIM_COLLISION_SOUND]); b = llGetLinkPrimitiveParams(LINK_SET, [PRIM_COLLISION_SOUND]); } }").ScriptState.Globals;

            object[] one = ((LSLList)g[0]).Data;
            Assert.That(one, Has.Length.EqualTo(2));
            Assert.That(one[0].ToString(), Is.EqualTo(boom.ToString()), "a key");
            Assert.That(Convert.ToSingle(one[1]), Is.EqualTo(0.4f).Within(0.0001f));
            Assert.That(((LSLList)g[1]).Data, Has.Length.EqualTo(6), "two values for each of the three prims, in link order");
        }

        [Test]
        public void APrimThatNeverHadACollisionSoundReadsANullKeyAndZero()
        {
            object[] g = Run(root, "list a; default { state_entry() { a = llGetPrimitiveParams([PRIM_COLLISION_SOUND]); } }").ScriptState.Globals;

            Assert.That(((LSLList)g[0]).Data[0].ToString(), Is.EqualTo(UUID.Zero.ToString()));
            Assert.That(Convert.ToSingle(((LSLList)g[0]).Data[1]), Is.EqualTo(0f));
        }

        [Test]
        public void TheErrorNamesTheFunctionAndDoesNotEchoTheScriptsString()
        {
            Say_("llLinkPlaySound(1, \"secret-text-1234\", 1.0, 0);");

            Assert.That(Say.Debug, Has.Count.EqualTo(1));
            Assert.That(Say.Debug[0], Does.Contain("llLinkPlaySound"));
            Assert.That(Say.Debug[0], Does.Not.Contain("secret-text-1234"));
        }

        [Test]
        public void ABlankSoundSuppressesTheCollisionSoundWithoutAnError()
        {
            Say_("llSetLinkPrimitiveParamsFast(2, [PRIM_COLLISION_SOUND, \"boom\", 0.4]);");

            Say_("llSetLinkPrimitiveParamsFast(2, [PRIM_COLLISION_SOUND, \"\", 0.4]);");

            Assert.That(kit[1].CollisionSound, Is.EqualTo(UUID.Zero));
            Assert.That(Say.Debug, Is.Empty);
        }

        [Test]
        public void ACollisionSoundThatIsNeitherInInventoryNorAKeyIsAnErrorAndLeavesTheOldOne()
        {
            Say_("llSetLinkPrimitiveParamsFast(2, [PRIM_COLLISION_SOUND, \"boom\", 0.4]);");

            Say_("llSetLinkPrimitiveParamsFast(2, [PRIM_COLLISION_SOUND, \"nope\", 0.9]);");

            Assert.That(kit[1].CollisionSound, Is.EqualTo(boom));
            Assert.That(kit[1].CollisionSoundVolume, Is.EqualTo(0.4f));
            Assert.That(Say.Debug, Has.Count.EqualTo(1));
        }

        [Test]
        public void TheCollisionSoundVolumeIsHeldBetweenZeroAndOne()
        {
            Say_("llSetLinkPrimitiveParamsFast(2, [PRIM_COLLISION_SOUND, \"boom\", 3.0]); llSetLinkPrimitiveParamsFast(3, [PRIM_COLLISION_SOUND, \"boom\", -3.0]);");

            Assert.That(kit[1].CollisionSoundVolume, Is.EqualTo(1f));
            Assert.That(kit[2].CollisionSoundVolume, Is.EqualTo(0f));
        }

        [Test]
        public void TheRuleAndLlCollisionSoundAreOneStoredSound()
        {
            Say_("llCollisionSound(\"boom\", 0.3);");
            object[] g = Run(root, "list a; default { state_entry() { a = llGetPrimitiveParams([PRIM_COLLISION_SOUND]); } }").ScriptState.Globals;
            Assert.That(((LSLList)g[0]).Data[0].ToString(), Is.EqualTo(boom.ToString()));
            Assert.That(Convert.ToSingle(((LSLList)g[0]).Data[1]), Is.EqualTo(0.3f).Within(0.0001f));

            Say_("llSetPrimitiveParams([PRIM_COLLISION_SOUND, \"boom\", 0.6]);");
            Assert.That(root.CollisionSoundVolume, Is.EqualTo(0.6f));
        }

        [Test]
        public void ARuleWithTooFewValuesStopsTheListWithoutSettingAnything()
        {
            Say_("llSetPrimitiveParams([PRIM_COLLISION_SOUND, \"boom\"]);");

            Assert.That(root.CollisionSound, Is.EqualTo(UUID.Zero));
        }
    }
}

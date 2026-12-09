using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Halcyon.Configuration;
using Halcyon.Framework;
using Halcyon.Region.ClientStack.LindenUDP;
using Halcyon.Region.Framework;
using Halcyon.Region.CoreModules.Avatar.GameControl;
using Halcyon.Region.CoreModules.Capabilities;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// The region's game-controller input (ADR scripting/0009 points 2, 3, 4, 5, 8 and 11): the feature every region advertises, the state the region keeps for each avatar, when it posts
    /// <c>game_control</c> (only when something changed, the mode included; the first state is a change; a late arrival is dropped by its Packet number), to whom (the scripts that hold
    /// <c>PERMISSION_GAME_CONTROL</c> from that avatar, checked when the event is sent) and from which presences (a root takes it, an avatar in transit keeps it without posting, a child forwards it while its window is open, a held avatar and any other child drop it) and what a crossing adds (ADR scripting/0009 point 7).
    /// </summary>
    [TestFixture]
    public class GameControlModuleTests
    {
        private const int GameControl = 0x100000;
        private const long TenMinutes = 10 * 60 * 1000;

        private Scene _scene;
        private GameControlModule _module;
        private RecordingGameControlEngine _engine;
        private long _now;
        private int _localId = 94000;

        private sealed class Resident
        {
            public MockClientAPI Client;
            public ScenePresence Presence;
            public UUID Id { get { return Client.AgentId; } }
        }

        [SetUp]
        public void SetUp()
        {
            _scene = SceneHelper.CreateFullScene(0, 1000, 1000, UUID.Random(), "gamecontrol");
            _engine = new RecordingGameControlEngine();
            _scene.RegisterModuleInterface<IScriptModule>(_engine);
            _scene.RegisterModuleInterface<ISimulatorFeaturesModule>(new SimulatorFeaturesModule());
            _now = 1_000_000;
            _module = new GameControlModule { Clock = () => _now };
            _module.Initialize(TomlConfigSource.Parse("[Startup]\n", "test"));
            _module.AddRegion(_scene);
            _module.RegionLoaded(_scene);
        }

        [TearDown]
        public void TearDown()
        {
            _module.RemoveRegion(_scene);
            SceneHelper.TearDownScene(_scene);
        }

        private Resident Avatar(bool child = false)
        {
            MockClientAPI client = new MockClientAPI { AgentId = UUID.Random(), Scene = _scene };
            ScenePresence presence = ControlsTestKit.Present(_scene, client, child);
            _scene.EventManager.TriggerOnNewClient(client);
            return new Resident { Client = client, Presence = presence };
        }

        private static GameControlState State(byte packet, short lx = 0, uint buttons = 0, byte mode = 0, short[] modeAxes = null, uint modeButtons = 0)
        {
            return new GameControlState(packet, mode, new short[] { lx }, buttons, modeAxes ?? new short[0], modeButtons);
        }

        /// <summary>A script item of an object in the region that holds <paramref name="mask"/> from <paramref name="granter"/>, as the engine tells the module when a grant includes the bit.</summary>
        private (SceneObjectPart Part, UUID Item) Holder(UUID granter, int mask = GameControl, bool register = true)
        {
            SceneObjectPart host = SceneUtil.RandomSOP("Root", (uint)_localId++);
            host.OwnerID = UUID.Random();
            _scene.AddNewSceneObject(new SceneObjectGroup(host), false);
            UUID item = UUID.Random();
            host.Inventory.AddInventoryItem(new TaskInventoryItem
            {
                ItemID = item, Name = "script", Type = (int)AssetType.LSLText, InvType = (int)InventoryType.LSL, AssetID = UUID.Random(), PermsGranter = granter, PermsMask = mask,
            }, false, false);
            if (register)
                _module.NoteGrant(granter, host.UUID, item);
            return (host, item);
        }

        private static void SetPerms(SceneObjectPart part, UUID item, UUID granter, int mask)
        {
            lock (part.TaskInventory)
            {
                part.TaskInventory[item].PermsGranter = granter;
                part.TaskInventory[item].PermsMask = mask;
            }
        }

        // ---------------------------------------------------------------- the feature

        [Test]
        public void EveryRegionAdvertisesGameControlEnabledWithNoSetting()
        {
            Assert.That(_scene.RequestModuleInterface<ISimulatorFeaturesModule>().TryGetFeature("GameControlEnabled", out OSD value), Is.True, "no operator setting: the module's start is the setting");
            Assert.That(value.AsBoolean(), Is.True);
            Assert.That(_scene.RequestModuleInterface<IGameControlModule>(), Is.SameAs(_module), "and the module is what the script engine asks for");
        }

        // ---------------------------------------------------------------- when it fires

        [Test]
        public void TheFirstStateIsAChangeAndAnIdenticalResendPostsNothing()
        {
            Resident a = Avatar();
            var (_, item) = Holder(a.Id);

            a.Client.RaiseGameControlData(State(1, lx: 100));
            a.Client.RaiseGameControlData(State(2, lx: 100));
            a.Client.RaiseGameControlData(State(3, lx: 100));

            Assert.That(_engine.Posts.Select(p => p.Item), Is.EqualTo(new[] { item }), "one event for the first state, none for the viewer's resends (a harmless repeat after a crossing is accepted, ADR question 7)");
        }

        [Test]
        public void AnAllZeroFirstStateStillCountsAsAChange()
        {
            Resident a = Avatar();
            Holder(a.Id);

            a.Client.RaiseGameControlData(State(1));

            Assert.That(_engine.Posts, Has.Count.EqualTo(1));
        }

        [Test]
        public void AChangeOfAnyOneInputPostsAndTheModeAloneIsAChange()
        {
            Resident a = Avatar();
            Holder(a.Id);
            byte packet = 0;
            a.Client.RaiseGameControlData(State(++packet));
            _engine.Clear();

            a.Client.RaiseGameControlData(State(++packet, lx: 5));
            Assert.That(_engine.Posts, Has.Count.EqualTo(1), "an axis");
            a.Client.RaiseGameControlData(State(++packet, lx: 5, buttons: 1));
            Assert.That(_engine.Posts, Has.Count.EqualTo(2), "a button");
            a.Client.RaiseGameControlData(State(++packet, lx: 5, buttons: 1, mode: 1));
            Assert.That(_engine.Posts, Has.Count.EqualTo(3), "the mode alone (question 2: the mode is part of the change)");
            a.Client.RaiseGameControlData(State(++packet, lx: 5, buttons: 1, mode: 1, modeAxes: new short[] { 0, 9 }));
            Assert.That(_engine.Posts, Has.Count.EqualTo(4), "a modal axis");
            a.Client.RaiseGameControlData(State(++packet, lx: 5, buttons: 1, mode: 1, modeAxes: new short[] { 0, 9 }, modeButtons: 0x800));
            Assert.That(_engine.Posts, Has.Count.EqualTo(5), "a modal button");
            a.Client.RaiseGameControlData(State(++packet, lx: 5, buttons: 1, mode: 1, modeAxes: new short[] { 0, 9, 0, 0 }, modeButtons: 0x800));
            Assert.That(_engine.Posts, Has.Count.EqualTo(5), "trailing zeros the viewer leaves out are not a change");
        }

        [Test]
        public void TheEventCarriesTheAvatarTheButtonsTheAxesAndTheModesSnapshot()
        {
            Resident a = Avatar();
            Holder(a.Id);

            a.Client.RaiseGameControlData(new GameControlState(9, 4, new short[] { 32767, -32768, 0, 0, 0, 16384 }, 0x80000001, new short[] { 1, 2, 640, 360, 16384 }, 0x801));

            GameControlPost post = _engine.Posts.Single().Post;
            Assert.That(post.Avatar, Is.EqualTo(a.Id));
            Assert.That(post.ButtonLevels, Is.EqualTo(unchecked((int)0x80000001)), "the 32-bit mask as an LSL integer: bit 31 is negative");
            Assert.That(post.Axes, Has.Length.EqualTo(6));
            Assert.That(post.Axes[0], Is.EqualTo(1f));
            Assert.That(post.Axes[1], Is.EqualTo(-1f), "-32768 is -1");
            Assert.That(post.Axes[5], Is.EqualTo(16384f / 32767f).Within(1e-6f));
            Assert.That(post.Mode, Is.EqualTo((byte)4));
            Assert.That(post.ModeButtons, Is.EqualTo(0x801u));
            Assert.That(post.ModeAxes, Is.EqualTo(new short[] { 1, 2, 640, 360, 16384 }), "kept as the viewer sent them: the mode functions convert");
        }

        // ---------------------------------------------------------------- who gets it

        [Test]
        public void EveryScriptThatHoldsItFromThatAvatarGetsTheEventAndNoOtherScriptDoes()
        {
            Resident a = Avatar();
            Resident b = Avatar();
            var one = Holder(a.Id);
            var two = Holder(a.Id);
            var ofB = Holder(b.Id);
            var noBit = Holder(a.Id, mask: 0x10);
            var notRegistered = Holder(a.Id, register: false);

            a.Client.RaiseGameControlData(State(1, lx: 7));

            Assert.That(_engine.Posts.Select(p => p.Item), Is.EquivalentTo(new[] { one.Item, two.Item }), "granted by this avatar and holding the bit; the others hold it from another avatar, or not at all, or never told the module");
            Assert.That(_engine.Posts.Select(p => p.Item), Does.Not.Contain(ofB.Item));
            Assert.That(_engine.Posts.Select(p => p.Item), Does.Not.Contain(noBit.Item));
            Assert.That(_engine.Posts.Select(p => p.Item), Does.Not.Contain(notRegistered.Item));
        }

        [Test]
        public void AScriptThatLostTheGrantIsNotSentTheEventAndIsForgotten()
        {
            Resident a = Avatar();
            var lost = Holder(a.Id);
            var cleared = Holder(a.Id);
            var regranted = Holder(a.Id);
            var kept = Holder(a.Id);
            SetPerms(lost.Part, lost.Item, UUID.Zero, 0);                       // released, reset, or asked for nothing
            SetPerms(cleared.Part, cleared.Item, a.Id, 0x10);                   // a new request without the bit
            SetPerms(regranted.Part, regranted.Item, UUID.Random(), GameControl);   // now granted by someone else
            Assert.That(_module.HolderCount(a.Id), Is.EqualTo(4), "the setup");

            a.Client.RaiseGameControlData(State(1, lx: 7));

            Assert.That(_engine.Posts.Select(p => p.Item), Is.EqualTo(new[] { kept.Item }));
            Assert.That(_module.HolderCount(a.Id), Is.EqualTo(1), "the holders that no longer hold it are dropped from the registry when they are found");
        }

        [Test]
        public void AScriptWhoseItemOrObjectIsGoneIsNotSentTheEvent()
        {
            Resident a = Avatar();
            var item = Holder(a.Id);
            var gone = Holder(a.Id);
            lock (gone.Part.TaskInventory)
                gone.Part.TaskInventory.Remove(gone.Item);
            var removedObject = Holder(a.Id);
            _scene.DeleteSceneObject(removedObject.Part.ParentGroup, false, false, false);

            a.Client.RaiseGameControlData(State(1, lx: 7));

            Assert.That(_engine.Posts.Select(p => p.Item), Is.EqualTo(new[] { item.Item }));
        }

        /// <summary>Review of brief 123 item B8, finding S4: an object that is in no scene for a moment (a group that arrives from a crossing, a take that is undone) comes back with its scripts and no load, so it must not be forgotten at the first event that finds it away.</summary>
        [Test]
        public void AnObjectThatIsBrieflyOutOfTheSceneKeepsItsRegistrationAndGetsEventsWhenItIsBack()
        {
            Resident a = Avatar();
            SceneObjectPart host = SceneUtil.RandomSOP("Root", (uint)_localId++);
            host.OwnerID = UUID.Random();
            UUID item = UUID.Random();
            _module.NoteGrant(a.Id, host.UUID, item);   // registered; the object is not in the scene yet

            a.Client.RaiseGameControlData(State(1, lx: 1));

            Assert.That(_engine.Posts, Is.Empty, "an object that is not in the scene is sent nothing");
            Assert.That(_module.HolderCount(a.Id), Is.EqualTo(1), "and is not forgotten for it");

            _scene.AddNewSceneObject(new SceneObjectGroup(host), false);
            host.Inventory.AddInventoryItem(new TaskInventoryItem
            {
                ItemID = item, Name = "script", Type = (int)AssetType.LSLText, InvType = (int)InventoryType.LSL, AssetID = UUID.Random(), PermsGranter = a.Id, PermsMask = GameControl,
            }, false, false);
            a.Client.RaiseGameControlData(State(2, lx: 2));

            Assert.That(_engine.Posts.Select(p => p.Item), Is.EqualTo(new[] { item }), "back in the scene, it is sent the next change");
        }

        [Test]
        public void AnObjectThatStaysOutOfTheSceneForTenMinutesIsForgotten()
        {
            Resident a = Avatar();
            SceneObjectPart host = SceneUtil.RandomSOP("Root", (uint)_localId++);
            UUID item = UUID.Random();
            _module.NoteGrant(a.Id, host.UUID, item);

            a.Client.RaiseGameControlData(State(1, lx: 1));
            _now += TenMinutes - 1000;
            a.Client.RaiseGameControlData(State(2, lx: 2));
            Assert.That(_module.HolderCount(a.Id), Is.EqualTo(1), "the setup: not yet");

            _now += 2000;
            a.Client.RaiseGameControlData(State(3, lx: 3));

            Assert.That(_module.HolderCount(a.Id), Is.EqualTo(0), "an object that never came back leaves no registration behind");
        }

        [Test]
        public void AnObjectThatCameBackStartsItsTenMinutesAgainTheNextTimeItIsAway()
        {
            Resident a = Avatar();
            var holder = Holder(a.Id);
            ReplaceItemAway(holder);
            a.Client.RaiseGameControlData(State(1, lx: 1));
            _now += TenMinutes - 1000;
            ReplaceItemBack(holder, a.Id);
            a.Client.RaiseGameControlData(State(2, lx: 2));   // seen again: the count of the time away is cleared
            ReplaceItemAway(holder);
            _now += 2000;

            a.Client.RaiseGameControlData(State(3, lx: 3));

            Assert.That(_module.HolderCount(a.Id), Is.EqualTo(1), "away for two seconds, not for ten minutes");
        }

        private static void ReplaceItemAway((SceneObjectPart Part, UUID Item) holder)
        {
            lock (holder.Part.TaskInventory)
                holder.Part.TaskInventory.Remove(holder.Item);
        }

        private static void ReplaceItemBack((SceneObjectPart Part, UUID Item) holder, UUID granter)
        {
            holder.Part.Inventory.AddInventoryItem(new TaskInventoryItem
            {
                ItemID = holder.Item, Name = "script", Type = (int)AssetType.LSLText, InvType = (int)InventoryType.LSL, AssetID = UUID.Random(), PermsGranter = granter, PermsMask = GameControl,
            }, false, false);
        }

        [Test]
        public void AScriptThatStartsWithTheBitAlreadyHeldFromAnAvatarIsRegistered()
        {
            Resident a = Avatar();
            var (part, item) = Holder(a.Id, register: false);

            _module.NoteScriptLoaded(part.UUID, item);
            a.Client.RaiseGameControlData(State(1, lx: 7));

            Assert.That(_engine.Posts.Select(p => p.Item), Is.EqualTo(new[] { item }), "a grant kept in the item's saved mask: the script is back, the registry is not");
        }

        [Test]
        public void ALoadedScriptThatHoldsNothingIsNotRegistered()
        {
            Resident a = Avatar();
            var (part, item) = Holder(a.Id, mask: 0x10, register: false);

            _module.NoteScriptLoaded(part.UUID, item);

            Assert.That(_module.HolderCount(a.Id), Is.EqualTo(0));
        }

        [Test]
        public void TheAvatarsOwnStateIsKeptApartFromEveryOtherAvatars()
        {
            Resident a = Avatar();
            Resident b = Avatar();
            var ofA = Holder(a.Id);
            var ofB = Holder(b.Id);

            a.Client.RaiseGameControlData(State(1, lx: 7));
            b.Client.RaiseGameControlData(State(1, lx: 7));
            a.Client.RaiseGameControlData(State(2, lx: 7));

            Assert.That(_engine.Posts.Select(p => p.Item), Is.EqualTo(new[] { ofA.Item, ofB.Item }), "each avatar's first state is a change, and each avatar's resend is not");
        }

        // ---------------------------------------------------------------- late arrivals

        [Test]
        public void AMessageThatIsNotOneToHundredTwentySevenAheadOfTheLastAcceptedIsDroppedAndTheStateIsNotMovedByIt()
        {
            Resident a = Avatar();
            Holder(a.Id);

            a.Client.RaiseGameControlData(State(10, lx: 1));
            Assert.That(_engine.Posts, Has.Count.EqualTo(1));

            a.Client.RaiseGameControlData(State(9, lx: 2));
            a.Client.RaiseGameControlData(State(10, lx: 3));
            Assert.That(_engine.Posts, Has.Count.EqualTo(1), "late (behind) and a duplicate number are both dropped");
            Assert.That(_module.LatestOf(a.Id).Axes[0], Is.EqualTo((short)1), "a dropped message changes nothing, not even the latest state");

            a.Client.RaiseGameControlData(State(11, lx: 2));
            Assert.That(_engine.Posts, Has.Count.EqualTo(2));
            a.Client.RaiseGameControlData(State((byte)(11 + 127), lx: 3));
            Assert.That(_engine.Posts, Has.Count.EqualTo(3), "127 ahead is the furthest accepted");
            a.Client.RaiseGameControlData(State(unchecked((byte)(11 + 127 + 128)), lx: 4));
            Assert.That(_engine.Posts, Has.Count.EqualTo(3), "128 ahead is behind, round the other way");
        }

        [Test]
        public void ThePacketNumberWrapsAtTwoHundredFiftySix()
        {
            Resident a = Avatar();
            Holder(a.Id);

            a.Client.RaiseGameControlData(State(250, lx: 1));
            a.Client.RaiseGameControlData(State(3, lx: 2));

            Assert.That(_engine.Posts, Has.Count.EqualTo(2), "3 is nine ahead of 250, modulo 256");
        }

        [Test]
        public void AfterASecondWithNoAcceptedMessageAnyNumberIsTakenSoALossBurstCannotLockTheAgentOut()
        {
            Resident a = Avatar();
            Holder(a.Id);
            a.Client.RaiseGameControlData(State(100, lx: 1));

            _now += 999;
            a.Client.RaiseGameControlData(State(50, lx: 2));
            Assert.That(_engine.Posts, Has.Count.EqualTo(1), "999 ms: still late");

            _now += 2;
            a.Client.RaiseGameControlData(State(50, lx: 2));
            Assert.That(_engine.Posts, Has.Count.EqualTo(2), "a second since the last message was accepted: whatever number it has is taken");

            a.Client.RaiseGameControlData(State(49, lx: 3));
            Assert.That(_engine.Posts, Has.Count.EqualTo(2), "and the check goes on from it");
        }

        [Test]
        public void ADroppedLateMessageDoesNotRestartTheSecond()
        {
            Resident a = Avatar();
            Holder(a.Id);
            a.Client.RaiseGameControlData(State(100, lx: 1));

            _now += 600;
            a.Client.RaiseGameControlData(State(50, lx: 2));
            _now += 600;
            a.Client.RaiseGameControlData(State(50, lx: 2));

            Assert.That(_engine.Posts, Has.Count.EqualTo(2), "1.2 s after the last accepted message, though 0.6 s after a dropped one");
        }

        // ---------------------------------------------------------------- which presences take it

        [Test]
        public void ARootTakesItAChildWithNoWindowDropsItAndAnAvatarInTransitKeepsItWithoutPosting()
        {
            Resident root = Avatar();
            Resident child = Avatar(child: true);
            Resident leaving = Avatar();
            ControlsTestKit.PutInTransit(_scene, leaving.Id);
            Holder(root.Id); Holder(child.Id); Holder(leaving.Id);

            Assert.That(root.Presence.GameControlRoute, Is.EqualTo(GameControlRoute.Take));
            Assert.That(child.Presence.GameControlRoute, Is.EqualTo(GameControlRoute.Drop), "a child with no window open: a neighbour's child, or a crossing that opened none");
            Assert.That(leaving.Presence.GameControlRoute, Is.EqualTo(GameControlRoute.Keep), "in transit: kept, and not posted (ADR scripting/0009 point 7.1)");

            root.Client.RaiseGameControlData(State(1, lx: 1));
            child.Client.RaiseGameControlData(State(1, lx: 1));
            leaving.Client.RaiseGameControlData(State(1, lx: 1));

            Assert.That(_engine.Posts, Has.Count.EqualTo(1), "only the root's reached its script");
            Assert.That(_module.LatestOf(child.Id), Is.Null, "nothing was kept for a presence that does not take it");
            Assert.That(_module.LatestOf(leaving.Id), Is.Not.Null, "the avatar in transit's latest state is kept");
        }

        [Test]
        public void ADeletedPresenceTakesNothing()
        {
            Resident a = Avatar();
            Holder(a.Id);
            typeof(EntityBase).GetField("m_isDeleted", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(a.Presence, true);

            a.Client.RaiseGameControlData(State(1, lx: 1));

            Assert.That(_engine.Posts, Is.Empty);
        }

        [Test]
        public void AMessageFromAClientWithNoPresenceIsDropped()
        {
            MockClientAPI stray = new MockClientAPI { AgentId = UUID.Random(), Scene = _scene };
            _scene.EventManager.TriggerOnNewClient(stray);
            Holder(stray.AgentId);

            stray.RaiseGameControlData(State(1, lx: 1));

            Assert.That(_engine.Posts, Is.Empty);
        }

        [Test]
        public void ARegionThatHasNoScriptEngineKeepsTheStateAndPostsNothing()
        {
            _scene.UnregisterModuleInterface<IScriptModule>(_engine);
            Resident a = Avatar();
            Holder(a.Id);

            Assert.DoesNotThrow(() => a.Client.RaiseGameControlData(State(1, lx: 1)));

            Assert.That(_module.LatestOf(a.Id), Is.Not.Null);
        }

        // ---------------------------------------------------------------- what a crossing adds (ADR scripting/0009 point 7)

        [Test]
        public void AStateKeptInTransitIsNotPostedAndALateOneIsRefusedLikeAnyOther()
        {
            Resident a = Avatar();
            Holder(a.Id);

            Assert.That(_module.Keep(a.Id, State(5, lx: 3)), Is.True);
            Assert.That(_module.Keep(a.Id, State(5, lx: 4)), Is.False, "the Packet rule holds for a kept state as for a taken one");
            Assert.That(_module.Keep(a.Id, State(6, lx: 4)), Is.True);

            Assert.That(_engine.Posts, Is.Empty, "nothing is posted by a region that does not hold the avatar's authority");
            Assert.That(_module.LatestOf(a.Id).Packet, Is.EqualTo((byte)6));
        }

        [Test]
        public void ResumingAfterTransitPostsTheKeptStateWhenItDiffersFromTheLastPostedAndNeverWhenItDoesNot()
        {
            Resident a = Avatar();
            Holder(a.Id);
            _module.ApplyAsFromViewer(a.Id, State(1, lx: 1));
            Assert.That(_engine.Posts, Has.Count.EqualTo(1));

            _module.Keep(a.Id, State(2, lx: 1));
            _module.ResumeAfterTransit(a.Id);
            Assert.That(_engine.Posts, Has.Count.EqualTo(1), "the same input as the last one posted");

            _module.Keep(a.Id, State(3, lx: 9));
            _module.ResumeAfterTransit(a.Id);
            Assert.That(_engine.Posts, Has.Count.EqualTo(2), "a change made while the avatar was in transit reaches the scripts when it is a root again");
            Assert.That(_engine.Posts[1].Post.Axes[0], Is.EqualTo(GameControlState.AxisValue(9)));

            _module.ResumeAfterTransit(a.Id);
            Assert.That(_engine.Posts, Has.Count.EqualTo(2), "and only once");
        }

        [Test]
        public void ARootThatNeverSentAnythingResumesWithNothingToPost()
        {
            Resident a = Avatar();
            Holder(a.Id);

            Assert.DoesNotThrow(() => _module.ResumeAfterTransit(a.Id));

            Assert.That(_engine.Posts, Is.Empty);
        }

        [Test]
        public void AStateKeptInTransitDoesNotHideTheChangeFromTheNextMessageOfTheViewer()
        {
            Resident a = Avatar();
            Holder(a.Id);
            _module.ApplyAsFromViewer(a.Id, State(1, lx: 1));
            _module.Keep(a.Id, State(2, lx: 7));

            Assert.That(_module.ApplyAsFromViewer(a.Id, State(3, lx: 7)), Is.EqualTo(GameControlOutcome.Changed), "the scripts never saw 7: it is compared with what was posted, not with what was kept");
            Assert.That(_engine.Posts, Has.Count.EqualTo(2));
        }

        [Test]
        public void DroppingAnAvatarsStateMakesTheNextMessageTheFirstAgain()
        {
            Resident a = Avatar();
            Holder(a.Id);
            _module.ApplyAsFromViewer(a.Id, State(1, lx: 1));

            _module.DropState(a.Id);

            Assert.That(_module.LatestOf(a.Id), Is.Null);
            Assert.That(_module.ApplyAsFromViewer(a.Id, State(1, lx: 1)), Is.EqualTo(GameControlOutcome.Changed));
            Assert.That(_module.HolderCount(a.Id), Is.EqualTo(1), "the scripts that hold the permission are not forgotten with the state");
        }

        [Test]
        public void AScriptThatLoadsWithTheBitHeldGetsOneEventWithTheRegionsCurrentState()
        {
            Resident a = Avatar();
            _module.ApplyAsFromViewer(a.Id, State(4, lx: 2, buttons: 3, mode: 1, modeAxes: new short[] { 5 }, modeButtons: 8));
            var (part, item) = Holder(a.Id, register: false);

            _module.NoteScriptLoaded(part.UUID, item);

            Assert.That(_engine.Posts, Has.Count.EqualTo(1), "one event, at the load");
            Assert.That(_engine.Posts[0].Item, Is.EqualTo(item));
            Assert.That(_engine.Posts[0].Post.Avatar, Is.EqualTo(a.Id));
            Assert.That(_engine.Posts[0].Post.ButtonLevels, Is.EqualTo(3));
            Assert.That(_engine.Posts[0].Post.Mode, Is.EqualTo((byte)1));
            Assert.That(_engine.Posts[0].Post.ModeAxes, Is.EqualTo(new short[] { 5 }));
        }

        [Test]
        public void TheLoadTimePostGoesToTheLoadedScriptOnlyAndNotToTheOthersThatHoldTheBit()
        {
            Resident a = Avatar();
            var (_, other) = Holder(a.Id);
            _module.ApplyAsFromViewer(a.Id, State(4, lx: 2));
            _engine.Clear();
            var (part, item) = Holder(a.Id, register: false);

            _module.NoteScriptLoaded(part.UUID, item);

            Assert.That(_engine.Posts.Select(p => p.Item), Is.EqualTo(new[] { item }));
            Assert.That(_engine.Posts.Any(p => p.Item == other), Is.False);
        }

        [Test]
        public void NoLoadTimePostWhenTheRegionHoldsNoStateForTheAvatarOrNotTheAvatarsAuthority()
        {
            Resident none = Avatar();
            var (p1, i1) = Holder(none.Id, register: false);
            _module.NoteScriptLoaded(p1.UUID, i1);
            Assert.That(_engine.Posts, Is.Empty, "no state: nothing to give");

            Resident leaving = Avatar();
            _module.ApplyAsFromViewer(leaving.Id, State(1, lx: 1));
            ControlsTestKit.PutInTransit(_scene, leaving.Id);
            var (p2, i2) = Holder(leaving.Id, register: false);
            _module.NoteScriptLoaded(p2.UUID, i2);
            Assert.That(_engine.Posts, Is.Empty, "the avatar is in transit: this region posts nothing now (7.5)");

            Resident away = Avatar();
            _module.Keep(away.Id, State(1, lx: 1));
            var (p3, i3) = Holder(away.Id, register: false);
            _module.NoteScriptLoaded(p3.UUID, i3);
            Assert.That(_engine.Posts, Is.Empty, "a state this region only kept, and never took as the viewer's, is not the region's to give");
        }

        // ---------------------------------------------------------------- the one place a state is taken

        [Test]
        public void ApplyingAStateAsIfFromTheViewerDoesWhatTheViewersOwnMessageDoes()
        {
            Resident a = Avatar();
            var (_, item) = Holder(a.Id);

            Assert.That(_module.ApplyAsFromViewer(a.Id, State(5, lx: 3)), Is.EqualTo(GameControlOutcome.Changed));
            Assert.That(_module.ApplyAsFromViewer(a.Id, State(6, lx: 3)), Is.EqualTo(GameControlOutcome.Unchanged));
            Assert.That(_module.ApplyAsFromViewer(a.Id, State(5, lx: 4)), Is.EqualTo(GameControlOutcome.Late));
            Assert.That(_module.ApplyAsFromViewer(a.Id, State(7, lx: 4)), Is.EqualTo(GameControlOutcome.Changed));

            Assert.That(_engine.Posts.Select(p => p.Item), Is.EqualTo(new[] { item, item }));
            Assert.That(_module.LatestOf(a.Id).Packet, Is.EqualTo((byte)7), "the last accepted Packet is kept with the state, for the region that takes the state on");
        }

        [Test]
        public void ANewClientOfTheSameAvatarIsListenedToOnceAndAClosedOneIsNot()
        {
            Resident a = Avatar();
            var (_, item) = Holder(a.Id);
            _scene.EventManager.TriggerOnNewClient(a.Client);   // the event a second circuit's client raises: one subscription each, never two for one client

            a.Client.RaiseGameControlData(State(1, lx: 1));

            Assert.That(_engine.Posts.Select(p => p.Item), Is.EqualTo(new[] { item }), "one event, not two");
        }

        [Test]
        public void AClosedClientForgetsTheStateSoTheNextMessageIsTheFirstAgain()
        {
            Resident a = Avatar();
            Holder(a.Id);
            a.Client.RaiseGameControlData(State(1, lx: 1));
            Assert.That(_module.LatestOf(a.Id), Is.Not.Null);

            _scene.EventManager.TriggerClientClosed(a.Id, _scene);

            Assert.That(_module.LatestOf(a.Id), Is.Null);
            Assert.That(_module.HolderCount(a.Id), Is.EqualTo(1), "the scripts that hold the permission keep it: the avatar may come back");
            a.Client.RaiseGameControlData(State(1, lx: 1));
            Assert.That(_engine.Posts, Has.Count.EqualTo(1), "the closed client's circuit is no longer listened to");
            Resident back = new Resident { Client = a.Client, Presence = a.Presence };
            _scene.EventManager.TriggerOnNewClient(back.Client);
            back.Client.RaiseGameControlData(State(1, lx: 1));
            Assert.That(_engine.Posts, Has.Count.EqualTo(2), "a state for an avatar the region knew nothing of is a first state again");
        }
    }

    /// <summary>
    /// The identity check on the viewer's GameControlData, as on its AgentUpdate: a message that names another avatar or another session changes nothing, however well-formed. The real handler of
    /// <see cref="LLClientView"/> is called on a view that has the ids and nothing else (a view needs a UDP circuit to be built the usual way, which the check does not touch).
    /// </summary>
    [TestFixture]
    public class GameControlPacketIdentityTests
    {
        private static readonly UUID Agent = UUID.Random();
        private static readonly UUID Session = UUID.Random();

        private LLClientView _view;
        private readonly List<GameControlState> _raised = new List<GameControlState>();

        [SetUp]
        public void SetUp()
        {
            _view = (LLClientView)RuntimeHelpers.GetUninitializedObject(typeof(LLClientView));
            typeof(LLClientView).GetField("m_agentId", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(_view, Agent);
            typeof(LLClientView).GetField("m_sessionId", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(_view, Session);
            _raised.Clear();
            _view.OnGameControlData += (client, state) => _raised.Add(state);
        }

        private static GameControlPacket Packet(UUID agent, UUID session)
        {
            return new GameControlPacket(agent, session, new GameControlState(1, 0, new short[] { 5 }, 0, new short[0], 0), reliable: false, resent: false, sequence: 1, appendedAcks: new uint[0]);
        }

        [Test]
        public void AMessageFromTheRightAgentAndSessionIsRaised()
        {
            Assert.That(_view.HandleGameControlData(Packet(Agent, Session)), Is.True);

            Assert.That(_raised, Has.Count.EqualTo(1));
            Assert.That(_raised[0].Axes[0], Is.EqualTo((short)5));
        }

        [Test]
        public void AMessageNamingAnotherAgentOrAnotherSessionChangesNothing()
        {
            Assert.That(_view.HandleGameControlData(Packet(UUID.Random(), Session)), Is.False, "another agent");
            Assert.That(_view.HandleGameControlData(Packet(Agent, UUID.Random())), Is.False, "another session");
            Assert.That(_view.HandleGameControlData(Packet(UUID.Zero, UUID.Zero)), Is.False, "no ids");

            Assert.That(_raised, Is.Empty);
        }

        [Test]
        public void AFrozenViewerIsNotListenedTo()
        {
            typeof(LLClientView).GetField("m_frozenUser", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(_view, true);

            Assert.That(_view.HandleGameControlData(Packet(Agent, Session)), Is.True, "handled, and ignored as every frozen avatar's input is");
            Assert.That(_raised, Is.Empty);
        }
    }
}

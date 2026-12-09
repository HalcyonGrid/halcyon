using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.Configuration;
using Halcyon.Framework;
using Halcyon.Framework.Communications.Messages;
using Halcyon.Region.CoreModules.Avatar.GameControl;
using Halcyon.Region.CoreModules.Capabilities;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// The viewer's game-controller state at a hold and along the forward pointers (ADR scripting/0009 points 7.4, 7.5, 7.6 and 7.7; ADR 0048 points 2 and 4): the forwarded state is the held avatar's input, applied
    /// through the module as the viewer's own and posted to the vehicle's scripts in the region that holds the avatar and nowhere else; a region with only a pointer relays field 14 along with the keys, at most 8 deep,
    /// and the relay ends where the keys end.
    /// </summary>
    public partial class HeldRideTests
    {
        private const int GameControlBit = 0x100000;

        private readonly Dictionary<Scene, (GameControlModule Module, RecordingGameControlEngine Engine)> _gameControl = new Dictionary<Scene, (GameControlModule, RecordingGameControlEngine)>();

        /// <summary>The game-controller module of a region of the test, with an engine that records what it posts.</summary>
        private (GameControlModule Module, RecordingGameControlEngine Engine) GameControlIn(Scene scene)
        {
            if (_gameControl.TryGetValue(scene, out var known))
                return known;
            RecordingGameControlEngine engine = new RecordingGameControlEngine();
            scene.RegisterModuleInterface<IScriptModule>(engine);
            scene.RegisterModuleInterface<ISimulatorFeaturesModule>(new SimulatorFeaturesModule());
            GameControlModule module = new GameControlModule();
            module.Initialize(TomlConfigSource.Parse("[Startup]\n", "test"));
            module.AddRegion(scene);
            module.RegionLoaded(scene);
            _gameControl[scene] = (module, engine);
            return (module, engine);
        }

        [TearDown]
        public void TearDownGameControl()
        {
            foreach (var pair in _gameControl)
                pair.Value.Module.RemoveRegion(pair.Key);
            _gameControl.Clear();
        }

        /// <summary>The vehicle's script, in the region the vehicle is in, holds <c>PERMISSION_GAME_CONTROL</c> from the rider and has loaded (as a script of an object that crossed in does).</summary>
        private void TheVehiclesScriptHoldsTheBit(Scene scene)
        {
            SceneObjectPart seat = scene.GetSceneObjectPart(_seat.UUID) ?? _seat;
            lock (seat.TaskInventory)
            {
                if (!seat.TaskInventory.TryGetValue(_script, out TaskInventoryItem item))
                    seat.TaskInventory[_script] = item = new TaskInventoryItem { ItemID = _script, Name = "drive", Type = 10 };
                item.PermsGranter = _client.AgentId;
                item.PermsMask = GameControlBit;
            }
            GameControlIn(scene).Module.NoteScriptLoaded(seat.UUID, _script);
        }

        private static GameControlState Stick(byte packet, short x, uint buttons = 0)
        {
            return new GameControlState(packet, 0, new short[] { x }, buttons, new short[0], 0);
        }

        private ControlsForwardMessage ControlsWith(ulong sender, uint epoch, uint sequence, uint flags, GameControlState state, uint hops = 0)
        {
            ControlsForwardMessage message = ControlsFrom(sender, epoch, sequence, flags, hops);
            message.GameControl = state == null ? null : ForwardedGameControl.From(state);
            return message;
        }

        // ---- 7.4: the held avatar and the vehicle's scripts ---------------------------------------------------------------------------------

        [Test]
        public void AForwardedStateReachesTheVehiclesScriptOfTheHeldAvatarAsTheViewersOwnAndOnlyOnChange()
        {
            var (module, engine) = GameControlIn(_scene);
            TheVehiclesScriptHoldsTheBit(_scene);
            Accept(5);
            Assert.That(_rider.IsHeld, Is.True);

            Assert.That(_scene.IncomingForwardedControls(_client.AgentId, ControlsWith(_sender, 5, 1, AtPos, Stick(10, 12000, 3))), Is.EqualTo(ControlsOutcome.Delivered));
            Assert.That(_scene.IncomingForwardedControls(_client.AgentId, ControlsWith(_sender, 5, 2, 0, Stick(11, 12000, 3))), Is.EqualTo(ControlsOutcome.Delivered));
            Assert.That(_scene.IncomingForwardedControls(_client.AgentId, ControlsWith(_sender, 5, 3, 0, Stick(12, -12000, 3))), Is.EqualTo(ControlsOutcome.Delivered));

            Assert.That(engine.Posts.Select(p => p.Item), Is.EqualTo(new[] { _script, _script }), "the first state and the change, not the repeat");
            Assert.That(engine.Posts[0].Post.Avatar, Is.EqualTo(_client.AgentId));
            Assert.That(engine.Posts[1].Post.Axes[0], Is.EqualTo(GameControlState.AxisValue(-12000)));
            Assert.That(module.LatestOf(_client.AgentId).Packet, Is.EqualTo((byte)12));
            Assert.That(_controlEvents.Select(e => e.Held).ToArray(), Is.EqualTo(new[] { ControlForward, 0u }), "and the keys reach the script as they did: the controller is beside them, not instead");
        }

        [Test]
        public void AMessageWithNoControllerStateReachesTheScriptsAsKeysAloneAsItDid()
        {
            var (_, engine) = GameControlIn(_scene);
            TheVehiclesScriptHoldsTheBit(_scene);
            Accept(5);

            Assert.That(SendControls(1, AtPos), Is.EqualTo(ControlsOutcome.Delivered));

            Assert.That(engine.Posts, Is.Empty);
            Assert.That(_controlEvents, Has.Count.EqualTo(1));
        }

        [Test]
        public void TheHeldAvatarsAttachmentsGetTheForwardedStateToo()
        {
            var (module, engine) = GameControlIn(_scene);
            Accept(5);
            SceneObjectPart hud = SceneUtil.RandomSOP("hud", 4242);
            hud.OwnerID = _client.AgentId;
            _scene.AddNewSceneObject(new SceneObjectGroup(hud), false);
            UUID hudScript = UUID.Random();
            hud.Inventory.AddInventoryItem(new TaskInventoryItem { ItemID = hudScript, Name = "hud script", Type = (int)AssetType.LSLText, InvType = (int)InventoryType.LSL, AssetID = UUID.Random(), PermsGranter = _client.AgentId, PermsMask = GameControlBit }, false, false);
            module.NoteScriptLoaded(hud.UUID, hudScript);

            _scene.IncomingForwardedControls(_client.AgentId, ControlsWith(_sender, 5, 1, AtPos, Stick(1, 500)));

            Assert.That(engine.Posts.Select(p => p.Item), Is.EqualTo(new[] { hudScript }), "a script of the avatar's own attachment that holds the bit gets the state while the avatar is held");
        }

        [Test]
        public void TheHeldAvatarTakesNoGameControlInputOfItsOwn()
        {
            var (module, engine) = GameControlIn(_scene);
            TheVehiclesScriptHoldsTheBit(_scene);
            _scene.EventManager.TriggerOnNewClient(_client);   // the parked circuit is the viewer's own: its events are listened to
            Accept(5);

            Assert.That(_rider.GameControlRoute, Is.EqualTo(GameControlRoute.Drop), "a held avatar takes no input of its own (ADR 0048 point 2)");
            _client.RaiseGameControlData(Stick(1, 9000));

            Assert.That(engine.Posts, Is.Empty);
            Assert.That(module.LatestOf(_client.AgentId), Is.Null);
            Assert.That(_rider.HasOpenIncomingControlsWindow, Is.True, "and it does not close the window that carries the keys");
        }

        [Test]
        public void ThePostingStopsWhenTheScriptNoLongerHoldsTheBit()
        {
            var (_, engine) = GameControlIn(_scene);
            TheVehiclesScriptHoldsTheBit(_scene);
            Accept(5);
            _scene.IncomingForwardedControls(_client.AgentId, ControlsWith(_sender, 5, 1, AtPos, Stick(1, 500)));
            Assert.That(engine.Posts, Has.Count.EqualTo(1));
            lock (_seat.TaskInventory)
                _seat.TaskInventory[_script].PermsMask = 0;

            _scene.IncomingForwardedControls(_client.AgentId, ControlsWith(_sender, 5, 2, AtPos, Stick(2, 900)));

            Assert.That(engine.Posts, Has.Count.EqualTo(1), "the item's own record decides, as for a root");
        }

        // ---- 7.5, 7.6: the relay along the pointers -----------------------------------------------------------------------------------------

        [Test]
        public void TheStateIsRelayedAlongTwoPointersAndPostedOnlyInTheRegionThatHoldsTheAvatar()
        {
            (Scene second, Scene third) = TheVehicleGoesOnTwice();
            var first = GameControlIn(_scene);
            var middle = GameControlIn(second);
            var holder = GameControlIn(third);
            TheVehiclesScriptHoldsTheBit(_scene);
            TheVehiclesScriptHoldsTheBit(second);
            TheVehiclesScriptHoldsTheBit(third);

            Assert.That(_scene.IncomingForwardedControls(_client.AgentId, ControlsWith(_sender, 5, 1, AtPos, Stick(1, 4000, 1))), Is.EqualTo(ControlsOutcome.Delivered));
            WaitFor(() => holder.Engine.Posts.Count > 0);

            Assert.That(holder.Engine.Posts, Has.Count.EqualTo(1), "the holder posts to the vehicle's script");
            Assert.That(holder.Engine.Posts[0].Post.Axes[0], Is.EqualTo(GameControlState.AxisValue(4000)));
            Assert.That(first.Engine.Posts, Is.Empty, "a region that holds only a forward pointer posts nothing (7.5)");
            Assert.That(middle.Engine.Posts, Is.Empty);
            Assert.That(first.Module.LatestOf(_client.AgentId), Is.Null, "and keeps no state: it only relays");
        }

        [Test]
        public void ARelayCopiesFieldFourteenAsItIsWithTheKeysAndOneMoreHop()
        {
            (Scene second, Scene third) = TheVehicleGoesOnTwice();
            List<ControlsForwardMessage> sent = new List<ControlsForwardMessage>();
            _scene.ForwardedControlsSender = (info, agent, message) => { lock (sent) sent.Add(message); return Task.FromResult((200, "OK")); };
            GameControlState state = new GameControlState(77, 4, new short[] { 1, -2, 3, -4, 5, -6 }, 0x80000005u, new short[] { 640, 360 }, 9);

            Assert.That(_scene.IncomingForwardedControls(_client.AgentId, ControlsWith(_sender, 5, 1, AtPos, state)), Is.EqualTo(ControlsOutcome.Delivered));
            WaitFor(() => { lock (sent) return sent.Count > 0; });
            Assert.That(_scene.IncomingForwardedControls(_client.AgentId, ControlsWith(_sender, 5, 2, 0, null)), Is.EqualTo(ControlsOutcome.Delivered));
            WaitFor(() => { lock (sent) return sent.Count > 1; });

            lock (sent)
            {
                GameControlState copied = sent[0].GameControl.ToState();
                Assert.That(copied.Packet, Is.EqualTo(state.Packet));
                Assert.That(copied.ActionMode, Is.EqualTo(state.ActionMode));
                Assert.That(copied.Axes, Is.EqualTo(state.Axes));
                Assert.That(copied.Buttons, Is.EqualTo(state.Buttons));
                Assert.That(copied.ModeAxes, Is.EqualTo(state.ModeAxes));
                Assert.That(copied.ModeButtons, Is.EqualTo(state.ModeButtons));
                Assert.That(sent[0].Hops, Is.EqualTo(1u));
                Assert.That(sent[1].GameControl, Is.Null, "a message that carried none carries none on: the relay adds nothing of its own");
            }
        }

        [Test]
        public void ARelayThatHasPassedThroughEightRegionsAlreadyEndsAndTheControllerStopsWithTheKeys()
        {
            (Scene second, Scene third) = TheVehicleGoesOnTwice();
            var holder = GameControlIn(third);
            TheVehiclesScriptHoldsTheBit(third);
            int sent = 0;
            _scene.ForwardedControlsSender = (info, agent, message) => { Interlocked.Increment(ref sent); return Task.FromResult((200, "OK")); };

            Assert.That(_scene.IncomingForwardedControls(_client.AgentId, ControlsWith(_sender, 5, 1, 1, Stick(1, 9), hops: (uint)AuthorityEpoch.MaxChainDepth)), Is.EqualTo(ControlsOutcome.WindowClosed));

            Thread.Sleep(150);
            Assert.That(sent, Is.EqualTo(0));
            Assert.That(holder.Engine.Posts, Is.Empty);
        }

        [Test]
        public void ARelayAtSevenRegionsStillCarriesTheControllerOnWithEight()
        {
            (Scene second, Scene third) = TheVehicleGoesOnTwice();
            List<ControlsForwardMessage> sent = new List<ControlsForwardMessage>();
            _scene.ForwardedControlsSender = (info, agent, message) => { lock (sent) sent.Add(message); return Task.FromResult((200, "OK")); };

            Assert.That(_scene.IncomingForwardedControls(_client.AgentId, ControlsWith(_sender, 5, 1, 1, Stick(3, 33), hops: (uint)AuthorityEpoch.MaxChainDepth - 1)), Is.EqualTo(ControlsOutcome.Delivered));

            WaitFor(() => { lock (sent) return sent.Count > 0; });
            lock (sent)
            {
                Assert.That(sent[0].Hops, Is.EqualTo((uint)AuthorityEpoch.MaxChainDepth));
                Assert.That(sent[0].GameControl.ToState().Axes[0], Is.EqualTo((short)33));
            }
        }

        [Test]
        public void ARegionOfThePreviousMinorOnTheWayEndsTheRelayAndTheControllerStopsWithTheKeys()
        {
            (Scene second, Scene third) = TheVehicleGoesOnTwice();
            int sent = 0;
            _scene.ForwardedControlsSender = (info, agent, message) => { Interlocked.Increment(ref sent); return Task.FromResult((400, "Invalid Request")); };

            Assert.That(_scene.IncomingForwardedControls(_client.AgentId, ControlsWith(_sender, 5, 1, 1, Stick(1, 5))), Is.EqualTo(ControlsOutcome.Delivered));
            WaitFor(() => Volatile.Read(ref sent) > 0);

            ControlsOutcome next = ControlsOutcome.Delivered;
            for (uint i = 2; i < 100 && next == ControlsOutcome.Delivered; i++)
            {
                Thread.Sleep(10);
                next = _scene.IncomingForwardedControls(_client.AgentId, ControlsWith(_sender, 5, i, (uint)(i % 2), Stick((byte)i, (short)i)));
            }
            Assert.That(next, Is.EqualTo(ControlsOutcome.WindowClosed), "keys and controller stop together, as the keys alone do today");
            int before = Volatile.Read(ref sent);
            Thread.Sleep(150);
            Assert.That(Volatile.Read(ref sent), Is.EqualTo(before));
        }

        [Test]
        public void ARelayedStateReachesTheVehiclesScriptInTheThirdRegionThroughTheLocalHops()
        {
            (Scene second, Scene third) = TheVehicleGoesOnTwice();
            var holder = GameControlIn(third);
            TheVehiclesScriptHoldsTheBit(third);

            for (uint i = 1; i <= 3; i++)
            {
                Assert.That(_scene.IncomingForwardedControls(_client.AgentId, ControlsWith(_sender, 5, i, 0, Stick((byte)i, (short)(i * 1000)))), Is.EqualTo(ControlsOutcome.Delivered));
                WaitFor(() => holder.Engine.Posts.Count >= i);
            }

            Assert.That(holder.Engine.Posts.Select(p => p.Post.Axes[0]).ToArray(), Is.EqualTo(new[] { GameControlState.AxisValue(1000), GameControlState.AxisValue(2000), GameControlState.AxisValue(3000) }), "in the order it was sent");
        }

        // ---- 7.6, 7.7: the takeover ---------------------------------------------------------------------------------------------------------

        [Test]
        public void AfterTheViewersFirstDirectGameControlDataTheHolderAnswers409AndTheRelayAndTheRegionBeforeItEnd()
        {
            JoinTheComms();
            Scene second = AddRegion(1001);
            TheRegionsKnowEachOther(_scene, second);
            MockClientAPI viewerAtSecond = new MockClientAPI { AgentId = _client.AgentId, SessionId = _client.SessionId, Scene = second };
            ScenePresence childAtSecond = ControlsTestKit.Present(second, viewerAtSecond, child: true);
            childAtSecond.ProvisionalClock = () => Interlocked.Read(ref _provisionalClock);
            var holder = GameControlIn(second);
            second.EventManager.TriggerOnNewClient(viewerAtSecond);
            Accept(5);
            CrossOn(_scene, second, _vehicle);
            TheVehiclesScriptHoldsTheBit(second);
            Assert.That(_scene.IncomingForwardedControls(_client.AgentId, ControlsWith(_sender, 5, 1, 1, Stick(1, 100))), Is.EqualTo(ControlsOutcome.Delivered));
            WaitFor(() => holder.Engine.Posts.Count > 0);

            viewerAtSecond.RaiseCompleteMovement();   // the viewer takes the avatar over at the holder
            viewerAtSecond.RaiseGameControlData(Stick(2, 300));   // and its own controller is the first thing it says

            Assert.That(second.IncomingForwardedControls(_client.AgentId, ControlsWith(_scene.RegionInfo.RegionHandle, 6, 9, 0, Stick(3, 400))), Is.EqualTo(ControlsOutcome.Direct), "the holder answers 409 direct");
            ControlsOutcome last = ControlsOutcome.Delivered;
            for (uint i = 2; i < 100 && last == ControlsOutcome.Delivered; i++)
            {
                Thread.Sleep(10);
                last = _scene.IncomingForwardedControls(_client.AgentId, ControlsWith(_sender, 5, i, (uint)(i % 2), Stick((byte)i, 5)));
            }
            Assert.That(last, Is.EqualTo(ControlsOutcome.Direct), "which ends the chain back to the region the viewer was attached to");
            Assert.That(holder.Module.LatestOf(_client.AgentId).Axes[0], Is.EqualTo((short)300), "and from then on the state is the viewer's own");
        }

        // ---- 7.6: a walker that crosses on alone ----------------------------------------------------------------------------------------------

        [Test]
        public void AWalkerThatCrossesOnAloneGetsNoRelayOfTheControllerEither()
        {
            Scene east = TheWalkersRegions()[1];
            var holder = GameControlIn(east);
            TheWalkerArrivesProvisionally();
            Step(_scene, 2);
            TheWalkerReachesTheEastEdge(_rider, _scene);
            WaitFor(() => _rider.PassedOn);
            int sent = 0;
            _scene.ForwardedControlsSender = (info, agent, message) => { Interlocked.Increment(ref sent); return Task.FromResult((200, "OK")); };

            ControlsOutcome outcome = _scene.IncomingForwardedControls(_client.AgentId, ControlsWith(_sender, 5, 1, AtPos, Stick(1, 500)));

            Assert.That(outcome, Is.Not.EqualTo(ControlsOutcome.Delivered));
            Thread.Sleep(150);
            Assert.That(sent, Is.EqualTo(0), "no relay window is made for a walker that crossed on alone (ADR 0048 point 12)");
            Assert.That(holder.Engine.Posts, Is.Empty);
        }

        /// <summary>Review of brief 123 item B8, finding N5: a region that passed the avatar on keeps no state of it, or a ride that comes back (B, C, B) would be given the old one by a script's load-time post.</summary>
        [Test]
        public void ARegionThatPassedTheAvatarOnKeepsNoControllerStateOfIt()
        {
            var (module, _) = GameControlIn(_scene);
            TheWalkersRegions();
            TheWalkerArrivesProvisionally();
            module.ApplyAsFromViewer(_client.AgentId, Stick(1, 500));
            Assert.That(module.LatestOf(_client.AgentId), Is.Not.Null, "the setup");
            Step(_scene, 2);
            TheWalkerReachesTheEastEdge(_rider, _scene);
            WaitFor(() => _rider.PassedOn);

            Assert.That(module.LatestOf(_client.AgentId), Is.Null, "the avatar went on: what this region held of its controller is stale from now on");
        }
    }
}

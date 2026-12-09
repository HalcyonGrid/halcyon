using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.Configuration;
using Halcyon.Framework;
using Halcyon.Framework.Communications.Messages;
using Halcyon.Region.CoreModules.Avatar.GameControl;
using Halcyon.Region.CoreModules.Capabilities;
using Halcyon.Region.CoreModules.ServiceConnectors.Interregion;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// The viewer's game-controller state at a crossing (ADR scripting/0009 point 7, handoff brief 123 item B8 session 2): it takes the movement keys' path. The region left keeps the latest state while the avatar
    /// is in transit (not posted), offers it to the forwarding window after the hand-off (at once when it changed, with the latest keys in the same snapshot), and drops its per-avatar state when the window ends. The
    /// region entered applies what it is forwarded as the viewer's own, posts to its scripts on change, and stops taking forwarded state at the viewer's first direct message. Never a position, a velocity or a force.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class GameControlCrossingTests
    {
        private const int GameControl = 0x100000;
        private const uint Forward = (uint)AgentManager.ControlFlags.AGENT_CONTROL_AT_POS;
        private const uint Fly = (uint)AgentManager.ControlFlags.AGENT_CONTROL_FLY;

        private Scene _scene;
        private GameControlModule _module;
        private RecordingGameControlEngine _engine;
        private RESTInterregionComms _comms;
        private ulong _sender;
        private long _now;
        private int _localId = 96000;
        private readonly List<ControlsForwardMessage> _sent = new List<ControlsForwardMessage>();
        private readonly List<ScenePresence> _windows = new List<ScenePresence>();

        [OneTimeSetUp]
        public void StartThePool()
        {
            try { Util.InitThreadPool(Util.PoolSelection.Default, 4); }
            catch (InvalidOperationException) { }
        }

        [SetUp]
        public void SetUp()
        {
            _sent.Clear();
            _windows.Clear();
            _scene = SceneHelper.CreateFullScene(0, 1000, 1000, UUID.Random(), "gamecontrolcrossing");
            _comms = new RESTInterregionComms();
            _comms.Initialize_Unittest(_scene);
            _comms.AddHTTPHandlers_Unittest();
            SimpleRegionInfo west = Neighbour(999, 1000);
            _sender = west.RegionHandle;
            _scene.SurroundingRegions.Registered = new RegisteredRegions(() => new List<SimpleRegionInfo> { west });
            _scene.ForwardedControlsSender = (_, __, message) =>
            {
                lock (_sent)
                    _sent.Add(message);
                return Task.FromResult((200, "OK"));
            };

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
            foreach (ScenePresence window in _windows)
                window.StopControlsForwarding();
            _module.RemoveRegion(_scene);
            SceneHelper.TearDownScene(_scene);
        }

        private static SimpleRegionInfo Neighbour(uint x, uint y)
        {
            return new SimpleRegionInfo(x, y, new IPEndPoint(IPAddress.Loopback, 9001), "127.0.0.1");
        }

        private sealed class Resident
        {
            public MockClientAPI Client;
            public ScenePresence Presence;
            public UUID Id { get { return Client.AgentId; } }
        }

        private Resident Avatar(bool child = false)
        {
            MockClientAPI client = new MockClientAPI { AgentId = UUID.Random(), SessionId = UUID.Random(), Scene = _scene };
            ScenePresence presence = ControlsTestKit.Present(_scene, client, child);
            _scene.EventManager.TriggerOnNewClient(client);
            return new Resident { Client = client, Presence = presence };
        }

        private static GameControlState State(byte packet, short lx = 0, uint buttons = 0, byte mode = 0)
        {
            return new GameControlState(packet, mode, new short[] { lx }, buttons, new short[0], 0);
        }

        private (SceneObjectPart Part, UUID Item) Holder(UUID granter)
        {
            SceneObjectPart host = SceneUtil.RandomSOP("Root", (uint)_localId++);
            host.OwnerID = UUID.Random();
            _scene.AddNewSceneObject(new SceneObjectGroup(host), false);
            UUID item = UUID.Random();
            host.Inventory.AddInventoryItem(new TaskInventoryItem
            {
                ItemID = item, Name = "script", Type = (int)AssetType.LSLText, InvType = (int)InventoryType.LSL, AssetID = UUID.Random(), PermsGranter = granter, PermsMask = GameControl,
            }, false, false);
            _module.NoteGrant(granter, host.UUID, item);
            return (host, item);
        }

        private ScenePresence OpenWindow(Resident leaving, uint initialFlags = 0, TimeSpan? lasts = null)
        {
            leaving.Presence.IsChildAgent = true;
            Assert.That(leaving.Presence.OpenControlsForwarding(Neighbour(1001, 1000), 7, initialFlags, lasts), Is.True);
            _windows.Add(leaving.Presence);
            return leaving.Presence;
        }

        private int Sent()
        {
            lock (_sent) return _sent.Count;
        }

        private static void WaitFor(Func<bool> condition, string what, int milliseconds = 3000)
        {
            DateTime until = DateTime.UtcNow.AddMilliseconds(milliseconds);
            while (!condition())
            {
                Assert.That(DateTime.UtcNow, Is.LessThan(until), "waited for " + what);
                Thread.Sleep(5);
            }
        }

        // ---- 7.1 and 7.5: the region left ----------------------------------------------------------------------------------------------------------------

        [Test]
        public void WhileTheAvatarIsInTransitTheLatestStateIsKeptAndNothingIsPosted()
        {
            Resident leaving = Avatar();
            Holder(leaving.Id);
            ControlsTestKit.PutInTransit(_scene, leaving.Id);

            leaving.Client.RaiseGameControlData(State(1, lx: 100));
            leaving.Client.RaiseGameControlData(State(2, lx: 200));

            Assert.That(_module.LatestOf(leaving.Id).Axes[0], Is.EqualTo((short)200), "the latest is kept");
            Assert.That(_engine.Posts, Is.Empty, "and the region left posts nothing while the avatar is in transit (7.5)");
            Assert.That(Sent(), Is.EqualTo(0), "nothing is sent either: no window is open yet");
        }

        [Test]
        public void ACrossingThatIsTakenBackPostsWhatWasKeptThatDiffersFromTheLastPosted()
        {
            Resident leaving = Avatar();
            Holder(leaving.Id);
            leaving.Client.RaiseGameControlData(State(1, lx: 100));
            Assert.That(_engine.Posts, Has.Count.EqualTo(1));
            ControlsTestKit.PutInTransit(_scene, leaving.Id);
            leaving.Client.RaiseGameControlData(State(2, lx: 300));
            Assert.That(_engine.Posts, Has.Count.EqualTo(1));

            ControlsTestKit.EndTransit(_scene, leaving.Id);
            leaving.Presence.IsChildAgent = true;
            leaving.Presence.MakeRootAgent(new Vector3(128f, 128f, 30f));

            Assert.That(_engine.Posts, Has.Count.EqualTo(2), "the avatar is a root again: the state the viewer sent meanwhile reaches the scripts");
            Assert.That(_engine.Posts[1].Post.Axes[0], Is.EqualTo(GameControlState.AxisValue(300)));
        }

        [Test]
        public void WhenTheWindowOpensWhatWasKeptInTransitIsOfferedWithTheKeysTheAvatarHolds()
        {
            Resident leaving = Avatar();
            ControlsTestKit.PutInTransit(_scene, leaving.Id);
            leaving.Presence.HandleAgentUpdate(null, ControlsTestKit.Update(leaving.Id, Forward));
            leaving.Client.RaiseGameControlData(State(9, lx: 4000, buttons: 5));

            OpenWindow(leaving, Forward);
            WaitFor(() => Sent() == 1, "the kept state");

            Assert.That(_sent[0].GameControl, Is.Not.Null);
            GameControlState state = _sent[0].GameControl.ToState();
            Assert.That(state.Axes[0], Is.EqualTo((short)4000));
            Assert.That(state.Buttons, Is.EqualTo(5u));
            Assert.That(state.Packet, Is.EqualTo((byte)9));
            Assert.That(_sent[0].ControlFlags, Is.EqualTo(Forward), "with the keys the avatar was left with");
            Assert.That(_engine.Posts, Is.Empty);
        }

        [Test]
        public void AWindowThatOpensWithNoStateKeptSendsNothingForTheController()
        {
            Resident leaving = Avatar();
            ControlsTestKit.PutInTransit(_scene, leaving.Id);

            OpenWindow(leaving);
            Thread.Sleep(80);

            Assert.That(Sent(), Is.EqualTo(0), "nothing to say yet: no controller, no keys after the update");
        }

        [Test]
        public void AfterTheHandOffAStateIsForwardedAtOnceAndPostedByNobodyHere()
        {
            Resident leaving = Avatar();
            Holder(leaving.Id);
            ScenePresence presence = OpenWindow(leaving);

            Assert.That(presence.GameControlRoute, Is.EqualTo(GameControlRoute.Forward));
            leaving.Client.RaiseGameControlData(State(1, lx: 1234, buttons: 9, mode: 2));
            WaitFor(() => Sent() == 1, "the forwarded state");

            GameControlState state = _sent[0].GameControl.ToState();
            Assert.That(state.Axes[0], Is.EqualTo((short)1234), "raw, unconverted");
            Assert.That(state.Buttons, Is.EqualTo(9u));
            Assert.That(state.ActionMode, Is.EqualTo((byte)2));
            Assert.That(_engine.Posts, Is.Empty, "never a region left after its hand-off (7.5)");
        }

        [Test]
        public void ARepeatOfTheSameStateWithANewPacketIsNotForwardedAtOnceAgain()
        {
            Resident leaving = Avatar();
            ScenePresence presence = OpenWindow(leaving);
            leaving.Client.RaiseGameControlData(State(1, lx: 7));
            WaitFor(() => Sent() == 1, "the first");

            for (byte p = 2; p < 12; p++)
                leaving.Client.RaiseGameControlData(State(p, lx: 7));
            Thread.Sleep(20);

            Assert.That(Sent(), Is.LessThan(3), "resends of the same input wait for the coalescing interval as keys do");
        }

        [Test]
        public void ALateStateIsDroppedAtTheRegionLeftAndNeverForwarded()
        {
            Resident leaving = Avatar();
            OpenWindow(leaving);
            leaving.Client.RaiseGameControlData(State(10, lx: 1));
            WaitFor(() => Sent() == 1, "the first");

            leaving.Client.RaiseGameControlData(State(9, lx: 999));
            Thread.Sleep(120);

            Assert.That(Sent(), Is.EqualTo(1));
            Assert.That(_module.LatestOf(leaving.Id).Axes[0], Is.EqualTo((short)1));
        }

        // ---- 7.3: one snapshot holds both ---------------------------------------------------------------------------------------------------------------

        [Test]
        public void AKeyUpdateCarriesTheLatestControllerStateAndAControllerUpdateCarriesTheLatestKeys()
        {
            Resident leaving = Avatar();
            ScenePresence presence = OpenWindow(leaving);

            presence.HandleAgentUpdate(null, ControlsTestKit.Update(leaving.Id, Forward));
            WaitFor(() => Sent() == 1, "the keys");
            leaving.Client.RaiseGameControlData(State(1, lx: 500));
            WaitFor(() => Sent() == 2, "the stick");
            presence.HandleAgentUpdate(null, ControlsTestKit.Update(leaving.Id, Forward | Fly));
            WaitFor(() => Sent() == 3, "the key change");

            Assert.That(_sent[0].GameControl, Is.Null, "no controller state yet: nothing to say");
            Assert.That(_sent[1].ControlFlags, Is.EqualTo(Forward), "the controller message holds the latest keys, not the keys of the crossing");
            Assert.That(_sent[1].GameControl.ToState().Axes[0], Is.EqualTo((short)500));
            Assert.That(_sent[2].ControlFlags, Is.EqualTo(Forward | Fly));
            Assert.That(_sent[2].GameControl.ToState().Axes[0], Is.EqualTo((short)500), "the key update carries the latest state: neither goes back in time");
        }

        [Test]
        public void NeitherTheKeysNorTheControllerGoBackInTimeWhenTheyAlternateQuickly()
        {
            Resident leaving = Avatar();
            ScenePresence presence = OpenWindow(leaving);

            for (int i = 1; i <= 30; i++)
            {
                presence.HandleAgentUpdate(null, ControlsTestKit.Update(leaving.Id, i % 2 == 0 ? Forward : 0u));
                leaving.Client.RaiseGameControlData(State((byte)i, lx: (short)(i * 10)));
            }
            WaitFor(() => { lock (_sent) return _sent.Count > 0 && _sent[^1].GameControl != null && _sent[^1].GameControl.ToState().Packet == 30; }, "the last message");

            lock (_sent)
            {
                short last = 0;
                foreach (ControlsForwardMessage message in _sent.Where(m => m.GameControl != null))
                {
                    short now = message.GameControl.ToState().Axes[0];
                    Assert.That(now, Is.GreaterThanOrEqualTo(last), "the controller never goes back");
                    last = now;
                }
                Assert.That(_sent[^1].ControlFlags, Is.EqualTo(Forward), "and the last keys are the latest keys (30 is even)");
            }
        }

        // ---- 7.1, 7.8, 7.9, 7.10: when the region left drops its state ----------------------------------------------------------------------------------------

        [Test]
        public void TheRegionLeftDropsItsStateWhenTheWindowEndsByItsTime()
        {
            Resident leaving = Avatar();
            OpenWindow(leaving, lasts: TimeSpan.FromMilliseconds(150));
            leaving.Client.RaiseGameControlData(State(1, lx: 1));
            Assert.That(_module.LatestOf(leaving.Id), Is.Not.Null);

            WaitFor(() => _module.LatestOf(leaving.Id) == null, "the state to be dropped");
        }

        [Test]
        public void TheRegionLeftDropsItsStateWhenTheRegionEnteredEndsTheWindow()
        {
            _scene.ForwardedControlsSender = (_, __, message) => Task.FromResult((409, "direct"));
            Resident leaving = Avatar();
            OpenWindow(leaving);

            leaving.Client.RaiseGameControlData(State(1, lx: 1));

            WaitFor(() => _module.LatestOf(leaving.Id) == null, "the state to be dropped");
        }

        [Test]
        public void ACrossingThatIsTakenBackKeepsTheStateBecauseTheAvatarIsARootHereAgain()
        {
            Resident leaving = Avatar();
            Holder(leaving.Id);
            ScenePresence presence = OpenWindow(leaving);
            leaving.Client.RaiseGameControlData(State(1, lx: 1));

            presence.MakeRootAgent(new Vector3(128f, 128f, 30f));
            Thread.Sleep(100);

            Assert.That(_module.LatestOf(leaving.Id), Is.Not.Null, "stopping the window is not its end");
            Assert.That(presence.GameControlRoute, Is.EqualTo(GameControlRoute.Take));
        }

        [Test]
        public void ACrossingThatOpenedNoWindowDropsTheStateAtOnceAndForwardsNothing()
        {
            Resident leaving = Avatar();
            ControlsTestKit.PutInTransit(_scene, leaving.Id);
            leaving.Client.RaiseGameControlData(State(1, lx: 1));
            Assert.That(_module.LatestOf(leaving.Id), Is.Not.Null);
            leaving.Presence.IsChildAgent = true;

            leaving.Presence.NoteNoControlsForwarding();   // the transit: no acknowledged epoch (a teleport, a region of 10.0.x), so no window

            Assert.That(_module.LatestOf(leaving.Id), Is.Null, "dropped at once");
            Assert.That(leaving.Presence.GameControlRoute, Is.EqualTo(GameControlRoute.Drop));
            leaving.Client.RaiseGameControlData(State(2, lx: 2));
            Thread.Sleep(80);
            Assert.That(Sent(), Is.EqualTo(0), "a teleport forwards nothing, a 10.0.x hop sends no acknowledgement: no window, so nothing goes");
            Assert.That(_module.LatestOf(leaving.Id), Is.Null, "and what the viewer sends after is not kept");
        }

        [Test]
        public void ACrossingOverTheWindowCapDropsTheStateToo()
        {
            Resident first = Avatar();
            ControlsTestKit.PutInTransit(_scene, first.Id);
            first.Client.RaiseGameControlData(State(1, lx: 1));
            first.Presence.IsChildAgent = true;
            for (int i = 0; i < ControlsForwardingRules.WindowsPerRegion; i++)
            {
                Resident other = Avatar(child: true);
                Assert.That(other.Presence.OpenControlsForwarding(Neighbour(1001, 1000), 7, 0), Is.True);
                _windows.Add(other.Presence);
            }

            Assert.That(first.Presence.OpenControlsForwarding(Neighbour(1001, 1000), 7, 0), Is.False, "the 65th");

            Assert.That(_module.LatestOf(first.Id), Is.Null, "no window: nothing is forwarded and the state is not kept");
        }

        // ---- 7.4, 7.7: the region entered ----------------------------------------------------------------------------------------------------------------

        private Resident Entered(uint epoch = 5)
        {
            Resident entered = Avatar(child: true);
            Assert.That(_scene.IncomingChildAgentDataUpdate2(ControlsTestKit.CrossingUpdate(entered.Id, _sender, epoch)), Is.EqualTo(ChildAgentUpdate2Response.Ok));
            Assert.That(entered.Presence.HasOpenIncomingControlsWindow, Is.True);
            return entered;
        }

        private ControlsForwardMessage Message(uint sequence, GameControlState state, uint flags = Forward, uint epoch = 5)
        {
            return new ControlsForwardMessage
            {
                SenderRegion = _sender, Epoch = epoch, Sequence = sequence, ControlFlags = flags, BodyRotation = Quaternion.Identity, HeadRotation = Quaternion.Identity,
                CameraAtAxis = Vector3.UnitX, CameraLeftAxis = Vector3.UnitY, CameraUpAxis = Vector3.UnitZ, Far = 64f, AgeMilliseconds = 5f,
                GameControl = state == null ? null : ForwardedGameControl.From(state),
            };
        }

        [Test]
        public void TheRegionEnteredAppliesAForwardedStateAsTheViewersOwnAndPostsOnChange()
        {
            Resident entered = Entered();
            var (_, item) = Holder(entered.Id);

            Assert.That(_scene.IncomingForwardedControls(entered.Id, Message(1, State(40, lx: 321, buttons: 6))), Is.EqualTo(ControlsOutcome.Delivered));
            Assert.That(_scene.IncomingForwardedControls(entered.Id, Message(2, State(41, lx: 321, buttons: 6), flags: 0)), Is.EqualTo(ControlsOutcome.Delivered));
            Assert.That(_scene.IncomingForwardedControls(entered.Id, Message(3, State(42, lx: 999, buttons: 6))), Is.EqualTo(ControlsOutcome.Delivered));

            Assert.That(_engine.Posts.Select(p => p.Item), Is.EqualTo(new[] { item, item }), "the first state counts as a change; a repeat with a new Packet posts nothing; a change posts");
            Assert.That(_engine.Posts[0].Post.Axes[0], Is.EqualTo(GameControlState.AxisValue(321)));
            Assert.That(_engine.Posts[0].Post.ButtonLevels, Is.EqualTo(6));
            Assert.That(_module.LatestOf(entered.Id).Packet, Is.EqualTo((byte)42), "the last accepted Packet is kept: the region goes on checking from it");
        }

        [Test]
        public void AMessageWithNoFieldFourteenChangesNothingForTheController()
        {
            Resident entered = Entered();
            Holder(entered.Id);

            Assert.That(_scene.IncomingForwardedControls(entered.Id, Message(1, null)), Is.EqualTo(ControlsOutcome.Delivered));

            Assert.That(_module.LatestOf(entered.Id), Is.Null);
            Assert.That(_engine.Posts, Is.Empty);
        }

        [Test]
        public void AMessageWithNoFieldFourteenLeavesTheStateAForwardedMessageSetBefore()
        {
            Resident entered = Entered();
            Holder(entered.Id);
            _scene.IncomingForwardedControls(entered.Id, Message(1, State(40, lx: 5)));

            _scene.IncomingForwardedControls(entered.Id, Message(2, null, flags: 0));

            Assert.That(_module.LatestOf(entered.Id).Axes[0], Is.EqualTo((short)5));
            Assert.That(_engine.Posts, Has.Count.EqualTo(1));
        }

        [Test]
        public void ALateForwardedStateIsDroppedByItsPacketNumberLikeTheViewersOwn()
        {
            Resident entered = Entered();
            Holder(entered.Id);
            _scene.IncomingForwardedControls(entered.Id, Message(1, State(100, lx: 1)));

            _scene.IncomingForwardedControls(entered.Id, Message(2, State(90, lx: 2)));

            Assert.That(_module.LatestOf(entered.Id).Axes[0], Is.EqualTo((short)1));
            Assert.That(_engine.Posts, Has.Count.EqualTo(1));
        }

        [Test]
        public void TheViewersFirstDirectStateAfterTheCrossingChecksItsPacketAgainstTheForwardedOne()
        {
            Resident entered = Entered();
            Holder(entered.Id);
            _scene.IncomingForwardedControls(entered.Id, Message(1, State(100, lx: 1)));

            entered.Client.RaiseGameControlData(State(99, lx: 2));   // older than the last forwarded: the region left sent a later one

            Assert.That(_module.LatestOf(entered.Id).Axes[0], Is.EqualTo((short)1), "the Packet crossed with the state, so a message older than it is late here too");
        }

        [Test]
        public void AControlsMessageNotAdmittedByTheWindowAppliesNothingOfTheController()
        {
            Resident entered = Entered();
            Holder(entered.Id);

            Assert.That(_scene.IncomingForwardedControls(entered.Id, Message(1, State(1, lx: 1), epoch: 4)), Is.Not.EqualTo(ControlsOutcome.Delivered), "an older epoch");
            Assert.That(_scene.IncomingForwardedControls(entered.Id, Message(1, State(1, lx: 1), epoch: 9)), Is.Not.EqualTo(ControlsOutcome.Delivered), "an epoch not taken");

            Assert.That(_module.LatestOf(entered.Id), Is.Null);
            Assert.That(_engine.Posts, Is.Empty);
        }

        [Test]
        public void ANonsenseKeysBodyChangesNothingOfTheController()
        {
            Resident entered = Entered();
            Holder(entered.Id);
            ControlsForwardMessage message = Message(1, State(1, lx: 1));
            message.BodyRotation = new Quaternion(float.NaN, 0f, 0f, 1f);

            _scene.IncomingForwardedControls(entered.Id, message);

            Assert.That(_module.LatestOf(entered.Id), Is.Null, "a message that is not taken is not taken whole");
        }

        [Test]
        public void TheViewersFirstDirectGameControlDataClosesTheIncomingWindow()
        {
            Resident entered = Entered();
            Assert.That(_scene.IncomingForwardedControls(entered.Id, Message(1, State(1, lx: 1))), Is.EqualTo(ControlsOutcome.Delivered));

            entered.Client.RaiseGameControlData(State(2, lx: 2));

            Assert.That(_scene.IncomingForwardedControls(entered.Id, Message(2, State(3, lx: 3))), Is.EqualTo(ControlsOutcome.Direct), "the viewer's own messages are here: what the region left forwards is older (409)");
        }

        [Test]
        public void TheViewersFirstDirectAgentUpdateStillClosesIt()
        {
            Resident entered = Entered();
            entered.Presence.HandleAgentUpdate(null, ControlsTestKit.Update(entered.Id, 0));

            Assert.That(_scene.IncomingForwardedControls(entered.Id, Message(1, State(3, lx: 3))), Is.EqualTo(ControlsOutcome.Direct));
        }

        [Test]
        public void ADirectStateOfAnAvatarInTransitAlsoClosesAWindowItHolds()
        {
            Resident entered = Entered();
            ControlsTestKit.PutInTransit(_scene, entered.Id);

            entered.Client.RaiseGameControlData(State(2, lx: 2));

            Assert.That(entered.Presence.HasOpenIncomingControlsWindow, Is.False, "as an AgentUpdate does, whatever the presence does with the message after");
        }

        [Test]
        public void ARootAvatarWhoseViewerHasNotSentYetTakesTheForwardedStateToo()
        {
            Resident entered = Entered();
            entered.Presence.IsChildAgent = false;   // the acceptance made it a root and the viewer's own messages have not come yet
            Holder(entered.Id);

            Assert.That(_scene.IncomingForwardedControls(entered.Id, Message(1, State(1, lx: 8))), Is.EqualTo(ControlsOutcome.Delivered));

            Assert.That(_engine.Posts, Has.Count.EqualTo(1));
        }

        [Test]
        public void TheRegionLeftAfterItsHandOffNeverPostsEvenIfAScriptLoadsThere()
        {
            Resident leaving = Avatar();
            leaving.Client.RaiseGameControlData(State(1, lx: 1));
            OpenWindow(leaving);
            SceneObjectPart host = SceneUtil.RandomSOP("Late", (uint)_localId++);
            _scene.AddNewSceneObject(new SceneObjectGroup(host), false);
            UUID item = UUID.Random();
            host.Inventory.AddInventoryItem(new TaskInventoryItem { ItemID = item, Name = "s", Type = (int)AssetType.LSLText, InvType = (int)InventoryType.LSL, AssetID = UUID.Random(), PermsGranter = leaving.Id, PermsMask = GameControl }, false, false);

            _module.NoteScriptLoaded(host.UUID, item);

            Assert.That(_engine.Posts, Is.Empty, "the authority is in the region entered: this region gives the script nothing (7.5)");
        }

        [Test]
        public void ThePresenceThatIsHeldTakesNoInputOfItsOwn()
        {
            Resident held = Avatar();
            Holder(held.Id);
            typeof(ScenePresence).GetField("m_held", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).SetValue(held.Presence, HeldRideOf());

            Assert.That(held.Presence.GameControlRoute, Is.EqualTo(GameControlRoute.Drop));
            held.Client.RaiseGameControlData(State(1, lx: 1));

            Assert.That(_engine.Posts, Is.Empty);
            Assert.That(_module.LatestOf(held.Id), Is.Null);
        }

        private static object HeldRideOf()
        {
            return System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(ScenePresence).GetNestedType("HeldRide", System.Reflection.BindingFlags.NonPublic));
        }
    }
}

using System;
using System.Collections.Generic;
using System.Net;
using System.Reflection;
using System.Threading;
using Halcyon.Framework;
using Halcyon.Framework.Communications.Messages;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// A ride's first hop (ADR 0048 points 1, 2, 3, 4 and 10; A8 stage 1): a vehicle crosses first and its riders after it, and at the <b>acceptance</b> of an acknowledged ride whose vehicle is here, the region entered
    /// makes the rider <b>held</b>: a root presence, seated, shown to the other viewers, with a stand-in client of the region's own in place of the viewer's, whose circuit is parked. The viewer's
    /// <c>CompleteAgentMovement</c> takes the held avatar over: the parked client is the avatar's again and the viewer-facing half of an arrival runs, and nothing changes for scripts or other viewers. A cancel before
    /// the commit undoes the hold; the 30 s, a log-off from the grid and a kick end the session as a logout looks.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class HeldRideTests
    {
        private const uint AtPos = (uint)AgentManager.ControlFlags.AGENT_CONTROL_AT_POS;
        private const uint ControlForward = 1;   // ScriptControlled.CONTROL_FWD
        private const ulong Chain = ControlsTestKit.Chain;

        private Scene _scene;
        private MockClientAPI _client;
        private ScenePresence _rider;
        private MockClientAPI _watcherClient;
        private ScenePresence _watcher;
        private SceneObjectGroup _vehicle;
        private SceneObjectPart _seat;
        private ulong _sender;
        private long _provisionalClock = 5_000;
        private uint _childId;

        /// <summary>What the scripts of the vehicle were told: the object's part and the agent, each time the region said a crossed avatar is ready.</summary>
        private readonly List<(SceneObjectPart Part, UUID Agent)> _ready = new List<(SceneObjectPart, UUID)>();
        /// <summary>The control events the scripts that took controls were given: the agent, what is held and what changed.</summary>
        private readonly List<(UUID Item, UUID Agent, uint Held, uint Changed)> _controlEvents = new List<(UUID, UUID, uint, uint)>();
        private readonly UUID _script = UUID.Random();
        /// <summary>How often the scripts were told to let go of the controls for good (a stand), and to let go of them as the crossing left them (the undo of the hold).</summary>
        private int _released;
        private int _withdrawn;
        private int _changedLink;
        private int _changedRegion;
        /// <summary>Run when a script is told its link changed: in the middle of a removal (the avatar stands up).</summary>
        private Action _whileChangedLink;

        [OneTimeSetUp]
        public void StartThePool()
        {
            try { Util.InitThreadPool(Util.PoolSelection.Default, 4); }
            catch (InvalidOperationException) { }
        }

        [SetUp]
        public void SetUp()
        {
            _ready.Clear();
            _controlEvents.Clear();
            _released = 0;
            _withdrawn = 0;
            _changedLink = 0;
            _changedRegion = 0;
            _whileWithdrawing = null;
            _whileChangedLink = null;
            _scene = SceneHelper.CreateFullScene(0, 1000, 1000);
            SimpleRegionInfo west = new SimpleRegionInfo(999, 1000, new IPEndPoint(IPAddress.Loopback, 9001), "127.0.0.1");
            _sender = west.RegionHandle;
            _scene.SurroundingRegions.Registered = new RegisteredRegions(() => new List<SimpleRegionInfo> { west });

            // the vehicle crossed first: it is in the scene, with a seat
            _seat = SceneUtil.RandomSOP("sled", 1);
            lock (_seat.TaskInventory)
                _seat.TaskInventory[_script] = new TaskInventoryItem { ItemID = _script, Name = "drive", Type = 10 };   // the vehicle's script: a stand tells every item of the object to let go
            _vehicle = new SceneObjectGroup(_seat);
            _scene.AddNewSceneObject(_vehicle, false);
            _vehicle.AvatarsToExpect = 1;   // what the region entered counts down, as the object's message said one rider is on its way

            // another resident, here as a root with a viewer: what the other viewers see
            _watcherClient = new MockClientAPI { AgentId = UUID.Random(), Scene = _scene };
            _watcher = ControlsTestKit.Present(_scene, _watcherClient, child: false);
            _watcher.AgentInRegion = AgentInRegionFlags.FullyInRegion;
            _watcher.Appearance = new AvatarAppearance(_watcherClient.AgentId);

            _client = new MockClientAPI { AgentId = UUID.Random(), Scene = _scene };
            _rider = ControlsTestKit.Present(_scene, _client, child: true);
            _rider.ProvisionalClock = () => Interlocked.Read(ref _provisionalClock);
            _childId = _rider.LocalId;

            // The vehicle's script, as the engine runs it: told that a crossed avatar is ready, it takes the controls again (LSLSystemAPI.OnGroupCrossedAvatarReady -> TakeControlsInternal: the presence's
            // registration, a handler for the controls to be released on a stand), and a control event reaches it as a TriggerControlEvent
            _scene.EventManager.OnCrossedAvatarReady += (part, agent) =>
            {
                _ready.Add((part, agent));
                ScenePresence presence = _scene.GetScenePresence(agent);
                presence.RegisterControlEventsToScript(-1, 0, (int)ControlForward, 1, 0, part.LocalId, _script, true);
                presence.OnMustReleaseControls += ReleaseControls;
                presence.OnMustWithdrawControls += WithdrawControls;
            };
            _scene.EventManager.OnScriptChangedEvent += (localId, change) =>
            {
                if ((change & (uint)Changed.LINK) != 0) { _changedLink++; _whileChangedLink?.Invoke(); }
                if ((change & (uint)Changed.REGION) != 0) _changedRegion++;
            };
            _scene.EventManager.OnScriptControlEvent += (localId, item, agent, held, changed) => _controlEvents.Add((item, agent, held, changed));
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(_scene);
        }

        private void ReleaseControls(ScenePresence presence, SceneObjectPart part, TaskInventoryItem item, bool silent)
        {
            _released++;
            presence.OnMustReleaseControls -= ReleaseControls;
            presence.OnMustWithdrawControls -= WithdrawControls;
            presence.UnRegisterControlEventsToScript(part.LocalId, _script, true);
        }

        /// <summary>Run when the scripts are told to let go of the controls as the crossing left them: in the middle of an undo.</summary>
        private Action _whileWithdrawing;

        private void WithdrawControls(ScenePresence presence, SceneObjectPart part, TaskInventoryItem item, bool silent)
        {
            _withdrawn++;
            _whileWithdrawing?.Invoke();
            presence.OnMustReleaseControls -= ReleaseControls;
            presence.OnMustWithdrawControls -= WithdrawControls;
            presence.UnRegisterControlEventsToScript(part.LocalId, _script, true);
        }

        private AgentData Ride(UUID agent, uint epoch, UUID? seat = null)
        {
            AgentData data = ControlsTestKit.CrossingUpdate(agent, _sender, epoch, AgentLocomotionFlags.Crossing, controlFlags: 0);
            data.Position = new Vector3(128f, 100f, 31f);
            data.Velocity = new Vector3(40f, 0f, 0f);
            data.SatOnGroup = _vehicle.UUID;
            data.SatOnPrim = seat ?? _seat.UUID;
            data.SatOnPrimOffset = new Vector3(0f, 0f, 0.5f);
            data.SerializedAttachments = null;
            data.AgentDataCreatedOn = _rider.CrossingClock();
            return data;
        }

        private ChildAgentUpdate2Response Accept(uint epoch)
        {
            return _scene.IncomingChildAgentDataUpdate2(Ride(_client.AgentId, epoch));
        }

        private ControlsOutcome SendControls(uint sequence, uint flags, uint epoch = 5)
        {
            return _scene.IncomingForwardedControls(_client.AgentId, new ControlsForwardMessage
            {
                SenderRegion = _sender, Epoch = epoch, Sequence = sequence, ControlFlags = flags,
                BodyRotation = Quaternion.Identity, HeadRotation = Quaternion.Identity,
                CameraAtAxis = Vector3.UnitX, CameraLeftAxis = Vector3.UnitY, CameraUpAxis = Vector3.UnitZ, Far = 64f,
            });
        }

        private static GridInstantMessage Message(UUID to, InstantMessageDialog dialog, string text)
        {
            return new GridInstantMessage { fromAgentID = UUID.Random().Guid, toAgentID = to.Guid, dialog = (byte)dialog, message = text, fromAgentName = "Someone" };
        }

        private static void WaitFor(Func<bool> condition)
        {
            for (int i = 0; i < 200 && !condition(); i++)
                Thread.Sleep(10);
        }

        private void PassTheDeadline()
        {
            Interlocked.Add(ref _provisionalClock, (long)HeldRules.Timeout.TotalMilliseconds + 1);
            _rider.Update();
            WaitForTheSessionToEnd();
        }

        /// <summary>The end of a held session at its time runs off the heartbeat.</summary>
        private void WaitForTheSessionToEnd()
        {
            WaitFor(() => _scene.GetScenePresence(_client.AgentId) == null);
            WaitFor(() => _client.ClosedCount > 0);
        }

        // ---- at the acceptance (point 3) ----------------------------------------------------------------------------------------------------

        [Test]
        public void AnAcknowledgedRideIsHeldAtTheAcceptance()
        {
            Assert.That(Accept(5), Is.EqualTo(ChildAgentUpdate2Response.Ok));

            Assert.That(_rider.IsHeld, Is.True);
            Assert.That(_rider.IsChildAgent, Is.False, "a held avatar is a root of the region: it is there for everyone");
            Assert.That(_rider.IsBot, Is.False, "the resident's own avatar, not a bot");
            Assert.That(_rider.ControllingClient, Is.InstanceOf<HeldClient>(), "its client is the region's stand-in");
            Assert.That(_rider.ControllingClient.AgentId, Is.EqualTo(_client.AgentId));
            Assert.That(_rider.ParkedClient, Is.SameAs(_client), "the viewer's circuit is kept, detached");
            Assert.That(_rider.LocalId, Is.Not.EqualTo(_childId), "a root takes a new local id");
            Assert.That(_scene.GetScenePresence(_client.AgentId), Is.SameAs(_rider), "the same presence");
            Assert.That(_vehicle.IsSeatedAnywhere(_client.AgentId), Is.True, "on its seat");
            Assert.That(_seat.NumAvatarsSeated, Is.EqualTo(1));
            Assert.That(_rider.PhysicsActor, Is.Null, "the object's physics carries a seated avatar");
            Assert.That(_ready, Has.Count.EqualTo(1), "the vehicle's scripts were told, once");
            Assert.That(_ready[0].Part, Is.SameAs(_seat));
            Assert.That(_rider.ScriptedControlCount, Is.EqualTo(1), "and took the controls again");
            Assert.That(_changedLink, Is.EqualTo(0), "seated as an arriving rider is: no changed event");
            Assert.That(_scene.IncomingCrossingQuery(_client.AgentId, _sender, Chain, 5), Is.EqualTo(CrossingAnswer.Root), "the region left is told the avatar is a root here");
        }

        [Test]
        public void OtherViewersAreSentTheHeldAvatarSeatedAndItsOwnViewerNothing()
        {
            Accept(5);

            Assert.That(_watcherClient.AvatarDataSent, Has.Some.EqualTo((_client.AgentId, _rider.LocalId, _seat.LocalId)), "the other viewers are sent its full update, seated on the seat");
            Assert.That(_client.AvatarDataSent, Is.Empty, "its own viewer is sent nothing of it (ADR 0048 context, viewers point 6)");
            Assert.That(_client.MovedIntoRegion, Is.EqualTo(0), "and no AgentMovementComplete");
            Assert.That(_client.KillsSent, Is.EqualTo(0));
        }

        [Test]
        public void TheRecrossGuardAndChangedRegionCountTheRiderAtTheAcceptance()
        {
            Accept(5);

            Assert.That(_vehicle.AvatarsToExpect, Is.EqualTo(0), "the rider's crossing is accepted: the object waits for nobody (ADR 0048 point 1)");
            Assert.That(_changedRegion, Is.EqualTo(1), "the vehicle's scripts get changed(CHANGED_REGION) when the last rider is held");
        }

        [Test]
        public void AForwardedKeyReachesTheScriptOfTheHeldAvatar()
        {
            Accept(5);

            Assert.That(SendControls(1, AtPos), Is.EqualTo(ControlsOutcome.Delivered));
            Assert.That(_controlEvents, Has.Count.EqualTo(1), "the vehicle's script gets the driver's key through the window");
            Assert.That(_controlEvents[0].Item, Is.EqualTo(_script));
            Assert.That(_controlEvents[0].Agent, Is.EqualTo(_client.AgentId));
            Assert.That(_controlEvents[0].Held, Is.EqualTo(ControlForward));

            Assert.That(SendControls(2, 0), Is.EqualTo(ControlsOutcome.Delivered));
            Assert.That(_controlEvents, Has.Count.EqualTo(2));
            Assert.That(_controlEvents[1].Held, Is.EqualTo(0u), "and the key coming up");
            Assert.That(_rider.AbsolutePosition, Is.Not.EqualTo(Vector3.Zero));
        }

        [Test]
        public void ARideWhoseSeatIsNotHereIsNotHeld()
        {
            AgentData data = Ride(_client.AgentId, 5, seat: UUID.Random());
            Assert.That(_scene.IncomingChildAgentDataUpdate2(data), Is.EqualTo(ChildAgentUpdate2Response.Ok));

            Assert.That(_rider.IsHeld, Is.False);
            Assert.That(_rider.IsChildAgent, Is.True);
            Assert.That(_ready, Is.Empty);
            Assert.That(_vehicle.IsSeatedAnywhere(_client.AgentId), Is.False);
        }

        [Test]
        public void ARideTheRegionLeftDidNotAcknowledgeIsNotHeldAndCountsDownAtTheRoot()
        {
            // a region of the previous minor sent no epoch: today's crossing, the root does everything (ADR 0047 point 7)
            Assert.That(_scene.IncomingChildAgentDataUpdate2(Ride(_client.AgentId, 0)), Is.EqualTo(ChildAgentUpdate2Response.Ok));

            Assert.That(_rider.IsHeld, Is.False);
            Assert.That(_rider.IsChildAgent, Is.True);
            Assert.That(_ready, Is.Empty);
            Assert.That(_vehicle.AvatarsToExpect, Is.EqualTo(1), "a ride that is not acknowledged counts down at its root, as in 10.0.x");
            Assert.That(SendControls(1, AtPos), Is.Not.EqualTo(ControlsOutcome.Delivered), "and nothing is forwarded to it");

            _rider.CompleteMovement();

            Assert.That(_rider.IsChildAgent, Is.False);
            Assert.That(_vehicle.IsSeatedAnywhere(_client.AgentId), Is.True, "the arrival seats it, as 10.0.x did");
            Assert.That(_vehicle.AvatarsToExpect, Is.EqualTo(0));
            Assert.That(_ready, Has.Count.EqualTo(1));
        }

        [Test]
        public void ARideWhoseWindowCouldNotBeOpenedIsNotAcknowledgedAndNotHeld()
        {
            // as many windows open as the region allows: the epoch is not acknowledged (ADR 0045 point 7), the region left forwards nothing and rolls back as 10.0.x did
            for (int i = 0; i < ControlsForwardingRules.WindowsPerRegion; i++)
            {
                MockClientAPI other = new MockClientAPI { AgentId = UUID.Random(), Scene = _scene };
                ScenePresence presence = ControlsTestKit.Present(_scene, other, child: true);
                Assert.That(presence.OpenIncomingControlsWindow(2), Is.True);
            }

            Accept(5);

            Assert.That(_rider.IsHeld, Is.False, "a crossing the region left was not told it took is not held: nobody would end it");
            Assert.That(_vehicle.IsSeatedAnywhere(_client.AgentId), Is.False);
        }

        [Test]
        public void ARegionHoldsAtMost64AvatarsAndRefusesTheNextRideBeforeAnythingChanges()
        {
            Assert.That(Accept(5), Is.EqualTo(ChildAgentUpdate2Response.Ok));
            for (int i = 1; i < HeldRules.PerRegion; i++)
            {
                MockClientAPI other = new MockClientAPI { AgentId = UUID.Random(), Scene = _scene };
                ScenePresence presence = ControlsTestKit.Present(_scene, other, child: true);
                Assert.That(_scene.IncomingChildAgentDataUpdate2(Ride(other.AgentId, 5)), Is.EqualTo(ChildAgentUpdate2Response.Ok), "rider " + i);
                Assert.That(presence.IsHeld, Is.True, "rider " + i);
                presence.CloseIncomingControlsWindow();   // the windows are not the bound here
            }

            MockClientAPI lastClient = new MockClientAPI { AgentId = UUID.Random(), Scene = _scene };
            ScenePresence over = ControlsTestKit.Present(_scene, lastClient, child: true);
            Assert.That(_scene.IncomingChildAgentDataUpdate2(Ride(lastClient.AgentId, 5)), Is.EqualTo(ChildAgentUpdate2Response.AccessDenied), "the region left bounces it");
            Assert.That(over.IsHeld, Is.False);
            Assert.That(over.IsChildAgent, Is.True);
            Assert.That(over.Authority.Epoch, Is.EqualTo(0u), "no epoch recorded");
            Assert.That(_scene.StatsReporter.Measurements.ProvisionalTotal(ProvisionalOutcome.OverCap), Is.EqualTo(1));

            // one of the 64 tried again (a higher epoch) is not counted twice
            Assert.That(Accept(6), Is.EqualTo(ChildAgentUpdate2Response.Ok));
        }

        // ---- the takeover (point 4) ---------------------------------------------------------------------------------------------------------

        [Test]
        public void TheParkedViewerTakesTheHeldAvatarOverAndNothingChangesForScriptsOrOtherViewers()
        {
            Accept(5);
            uint rootId = _rider.LocalId;
            int watcherKills = _watcherClient.KillsSent;

            _client.RaiseCompleteMovement();   // the viewer's CompleteAgentMovement, on its parked circuit

            Assert.That(_rider.IsHeld, Is.False);
            Assert.That(_rider.IsChildAgent, Is.False);
            Assert.That(_rider.ControllingClient, Is.SameAs(_client), "the viewer's client is the avatar's again");
            Assert.That(_rider.ParkedClient, Is.Null);
            Assert.That(_rider.LocalId, Is.EqualTo(rootId), "the same local id");
            Assert.That(_vehicle.IsSeatedAnywhere(_client.AgentId), Is.True, "the same seat");
            Assert.That(_ready, Has.Count.EqualTo(1), "the scripts are not told again");
            Assert.That(_rider.ScriptedControlCount, Is.EqualTo(1), "the same controls");
            Assert.That(_changedLink, Is.EqualTo(0));
            Assert.That(_watcherClient.KillsSent, Is.EqualTo(watcherKills), "the other viewers are sent no kill");
            Assert.That(_client.MovedIntoRegion, Is.EqualTo(1), "the viewer is told it is in the region");
            Assert.That(_scene.IncomingCrossingQuery(_client.AgentId, _sender, Chain, 5), Is.EqualTo(CrossingAnswer.Root));

            WaitFor(() => _client.AvatarDataSentOf(_client.AgentId) > 0);
            Assert.That(_client.AvatarDataSent, Has.Some.EqualTo((_client.AgentId, rootId, _seat.LocalId)), "its own full update, seated: the seat is its parent");

            // the viewer's own keys now reach the script directly
            _rider.HandleAgentUpdate(_client, ControlsTestKit.Update(_client.AgentId, AtPos));
            Assert.That(_controlEvents[^1].Held, Is.EqualTo(ControlForward));
        }

        [Test]
        public void TheTakeoverSendsAgentMovementCompleteOnce()
        {
            Accept(5);

            _client.RaiseCompleteMovement();
            _client.RaiseCompleteMovement();
            _rider.CompleteMovement();

            Assert.That(_client.MovedIntoRegion, Is.EqualTo(1));
        }

        [Test]
        public void TheStandInsInputGoesNowhereAndTheViewersComesInAfterTheTakeover()
        {
            Accept(5);
            HeldClient standIn = (HeldClient)_rider.ControllingClient;

            // while held, the parked viewer's own agent updates are not the presence's: nothing is registered on it but the takeover
            _rider.HandleAgentUpdate(standIn, ControlsTestKit.Update(_client.AgentId, 0));
            _client.RaiseCompleteMovement();

            Assert.That(_rider.ControllingClient, Is.SameAs(_client));
            Assert.That(standIn.IsActive, Is.False, "the stand-in is retired");
        }

        // ---- what a held avatar does not hear, and what it keeps (point 2) ------------------------------------------------------------------

        [Test]
        public void InstantMessagesToAHeldAvatarAreKeptAndDeliveredAtTheTakeoverInOrder()
        {
            Accept(5);
            IClientAPI standIn = _rider.ControllingClient;

            standIn.SendInstantMessage(Message(_client.AgentId, InstantMessageDialog.MessageFromAgent, "one"));
            standIn.SendInstantMessage(Message(_client.AgentId, InstantMessageDialog.InventoryOffered, "two"));
            standIn.SendInstantMessage(Message(_client.AgentId, InstantMessageDialog.RequestTeleport, "a teleport offer"));
            standIn.SendInstantMessage(Message(_client.AgentId, InstantMessageDialog.StartTyping, "typing"));
            standIn.SendInstantMessage(Message(_client.AgentId, InstantMessageDialog.MessageFromAgent, "three"));
            Assert.That(_client.InstantMessages, Is.Empty, "nothing reaches the viewer while it is parked");

            _client.RaiseCompleteMovement();

            Assert.That(_client.InstantMessages.ConvertAll(m => m.message), Is.EqualTo(new[] { "one", "two", "three" }), "the messages and the inventory offer, in order; the teleport offer and the typing notice are dropped");

            // a message sent to the old stand-in by a caller that read the client just before the takeover goes on to the viewer
            standIn.SendInstantMessage(Message(_client.AgentId, InstantMessageDialog.MessageFromAgent, "late"));
            Assert.That(_client.InstantMessages, Has.Count.EqualTo(4));
        }

        [Test]
        public void TheStandInKeepsFiftyMessagesAndHandsTheOldestOn()
        {
            Accept(5);
            HeldClient standIn = (HeldClient)_rider.ControllingClient;
            List<GridInstantMessage> handedOn = new List<GridInstantMessage>();
            standIn.MessageNotKept = handedOn.Add;

            for (int i = 0; i <= HeldClient.MaxQueuedMessages; i++)
                standIn.SendInstantMessage(Message(_client.AgentId, InstantMessageDialog.MessageFromAgent, "m" + i));

            Assert.That(standIn.QueuedMessageCount, Is.EqualTo(HeldClient.MaxQueuedMessages));
            Assert.That(handedOn.ConvertAll(m => m.message), Is.EqualTo(new[] { "m0" }), "the oldest is handed to the offline store's seam");
        }

        [Test]
        public void AHeldAvatarCannotHearAndItsViewerIsToldNothing()
        {
            Accept(5);
            IClientAPI standIn = _rider.ControllingClient;

            standIn.SendChatMessage("hello", (byte)ChatTypeEnum.Say, Vector3.Zero, "Someone", UUID.Random(), UUID.Zero, 1, 1);
            standIn.SendAlertMessage("an alert");
            standIn.SendDialog("box", UUID.Random(), UUID.Random(), "Some", "One", "a dialog", UUID.Random(), 0, new string[] { "OK" });
            _rider.MessageToUserFromServer("a message from the region");

            _client.RaiseCompleteMovement();

            Assert.That(_client.ChatLines, Is.Empty, "chat and dialogs to a held avatar are dropped, not delivered later");
        }

        [Test]
        public void AHeldAvatarCannotBeHurtUntilTheTakeover()
        {
            Accept(5);
            _rider.Invulnerable = false;   // a parcel that allows damage
            Assert.That(_rider.CanBeDamaged, Is.False, "no viewer is there to be told of a death");

            _client.RaiseCompleteMovement();

            Assert.That(_rider.CanBeDamaged, Is.True);
        }

        [Test]
        public void TheRemovalOfAHeldAvatarDoesNotLogItOutAtTheUserServer()
        {
            Accept(5);

            Assert.That(Scene.RemovalLogsOff(_rider), Is.False, "a held avatar's session ends through ADR 0048 point 6, not logout_of_simulator");
            _client.RaiseCompleteMovement();
            Assert.That(Scene.RemovalLogsOff(_rider), Is.True, "a root with its viewer logs off as ever");
        }

        [Test]
        public void TheParkedCircuitIsStillServicedByTheRegionsUdpLoop()
        {
            Accept(5);
            List<IClientAPI> circuits = new List<IClientAPI>();

            _scene.ForEachClientCircuit(circuits.Add);

            Assert.That(circuits, Has.Member(_client), "the parked circuit gets its acks, resends and pings: it is still the viewer's circuit");
            Assert.That(circuits, Has.Member(_watcherClient));
        }

        // ---- undone by a cancel (point 3) ---------------------------------------------------------------------------------------------------

        [Test]
        public void ACancelUndoesTheHoldAndTheViewersCircuitIsTheChildsAgain()
        {
            Accept(5);
            _rider.ControllingClient.SendInstantMessage(Message(_client.AgentId, InstantMessageDialog.MessageFromAgent, "kept"));
            int watcherKills = _watcherClient.KillsSent;

            Assert.That(_scene.IncomingCrossingCancel(_client.AgentId, _sender, Chain, 5), Is.EqualTo(CrossingAnswer.Removed));

            Assert.That(_rider.IsHeld, Is.False);
            Assert.That(_rider.IsChildAgent, Is.True, "a child again");
            Assert.That(_rider.ControllingClient, Is.SameAs(_client), "with the viewer's circuit");
            Assert.That(_rider.ParkedClient, Is.Null);
            Assert.That(_vehicle.IsSeatedAnywhere(_client.AgentId), Is.False, "off the seat");
            Assert.That(_seat.NumAvatarsSeated, Is.EqualTo(0));
            Assert.That(_rider.ScriptedControlCount, Is.EqualTo(0), "no script holds the controls of an avatar that is not here");
            Assert.That(_withdrawn, Is.EqualTo(1), "the script let go of the controls as the crossing left them");
            Assert.That(_released, Is.EqualTo(0), "and kept its permission (ADR 0047 point 7)");
            Assert.That(_changedLink, Is.EqualTo(0), "the hold is undone silently");
            Assert.That(_watcherClient.KillsSent, Is.GreaterThan(watcherKills), "the viewers here are sent its kill");
            Assert.That(_vehicle.AvatarsToExpect, Is.EqualTo(1), "the object counts the rider as not arrived again");
            Assert.That(_client.InstantMessages.ConvertAll(m => m.message), Is.EqualTo(new[] { "kept" }), "a kept message goes to the viewer");
            Assert.That(_scene.IncomingCrossingQuery(_client.AgentId, _sender, Chain, 5), Is.EqualTo(CrossingAnswer.Unknown), "the region left may take the avatar back");

            _client.RaiseCompleteMovement();
            _rider.CompleteMovement();
            Assert.That(_rider.IsChildAgent, Is.True, "a late arrival of that crossing is refused: no second root");
            Assert.That(_client.MovedIntoRegion, Is.EqualTo(0));
        }

        [Test]
        public void ACancelBeforeTheUpdateHoldsNothingAndTheLateUpdateIsRefused()
        {
            Assert.That(_scene.IncomingCrossingCancel(_client.AgentId, _sender, Chain, 5), Is.EqualTo(CrossingAnswer.Recorded));

            Assert.That(Accept(5), Is.EqualTo(ChildAgentUpdate2Response.AccessDenied));
            Assert.That(_rider.IsHeld, Is.False);
            Assert.That(_ready, Is.Empty);
            Assert.That(_vehicle.IsSeatedAnywhere(_client.AgentId), Is.False);
        }

        [Test]
        public void ARetryWithAHigherEpochKeepsTheOneHoldAndItsFirstDeadline()
        {
            Accept(5);
            uint rootId = _rider.LocalId;

            Assert.That(Accept(6), Is.EqualTo(ChildAgentUpdate2Response.Ok));

            Assert.That(_rider.IsHeld, Is.True);
            Assert.That(_rider.LocalId, Is.EqualTo(rootId));
            Assert.That(_ready, Has.Count.EqualTo(1), "the scripts are told once for one ride");
            Assert.That(_rider.ScriptedControlCount, Is.EqualTo(1));
            Assert.That(_rider.Authority.Epoch, Is.EqualTo(6u), "the retry's epoch is taken");
            Assert.That(_scene.IncomingCrossingQuery(_client.AgentId, _sender, Chain, 6), Is.EqualTo(CrossingAnswer.Root), "and the region left is answered for it");
            Assert.That(SendControls(1, AtPos, epoch: 6), Is.EqualTo(ControlsOutcome.Delivered), "its controls are taken");

            Interlocked.Add(ref _provisionalClock, (long)HeldRules.Timeout.TotalMilliseconds - 1_000);
            _rider.Update();
            Assert.That(_rider.IsHeld, Is.True, "a second before the 30 s");
            Interlocked.Add(ref _provisionalClock, 1_001);
            _rider.Update();
            WaitForTheSessionToEnd();
            Assert.That(_scene.GetScenePresence(_client.AgentId), Is.Null, "30 s from the first acceptance, not the retry (ADR 0048 point 6)");
        }

        // ---- the end of the session (point 6, the region's part) ----------------------------------------------------------------------------

        [Test]
        public void AtThirtySecondsTheSessionEndsAsALogoutLooks()
        {
            Accept(5);
            int watcherKills = _watcherClient.KillsSent;
            Interlocked.Add(ref _provisionalClock, (long)HeldRules.Timeout.TotalMilliseconds - 1_000);
            _rider.Update();
            Assert.That(_rider.IsHeld, Is.True, "a second before");

            Interlocked.Add(ref _provisionalClock, 1_001);
            _rider.Update();
            WaitForTheSessionToEnd();

            Assert.That(_scene.GetScenePresence(_client.AgentId), Is.Null, "the held avatar is removed");
            Assert.That(_changedLink, Is.GreaterThan(0), "it stood up: the vehicle's scripts get changed(CHANGED_LINK)");
            Assert.That(_vehicle.IsSeatedAnywhere(_client.AgentId), Is.False);
            Assert.That(_watcherClient.KillsSent, Is.GreaterThan(watcherKills), "the viewers here are sent its kill");
            Assert.That(_client.ClosedCount, Is.EqualTo(1), "the parked circuit is closed");
            Assert.That(_scene.IncomingCrossingQuery(_client.AgentId, _sender, Chain, 5), Is.EqualTo(CrossingAnswer.Superseded), "a ride that was taken is never answered unknown (ADR 0048 point 7)");
            Assert.That(_scene.StatsReporter.Measurements.ProvisionalTotal(ProvisionalOutcome.TimedOut), Is.EqualTo(1));
        }

        [Test]
        public void AtThirtySecondsTheParkedCircuitIsClosedWithoutAKick()
        {
            // the region entered cannot tell whether the ride committed: its viewer may be live in the region left, and a kick names no region (ADR 0048, amendment 2026-12-07)
            Accept(5);

            PassTheDeadline();

            Assert.That(_client.KickedEvenIfChildWith, Is.Null, "no kick on the parked circuit");
            Assert.That(_client.KickedWith, Is.Null);
            Assert.That(_client.ClosedCount, Is.EqualTo(1), "it is closed silently");
        }

        [Test]
        public void ALogOffFromTheGridWithTheHeldSessionEndsItAndAWrongOneDoesNot()
        {
            UUID secure = UUID.Random();
            _client.SecureSessionId = secure;
            Accept(5);

            _scene.HandleLogOffUserFromGrid(_client.AgentId, UUID.Random(), "not this one");
            Assert.That(_rider.IsHeld, Is.True, "a wrong session drops nothing");
            Assert.That(_client.KickedEvenIfChildWith, Is.Null);

            _scene.HandleLogOffUserFromGrid(_client.AgentId, secure, "You logged in elsewhere");

            Assert.That(_scene.GetScenePresence(_client.AgentId), Is.Null);
            Assert.That(_client.KickedEvenIfChildWith, Is.EqualTo("You logged in elsewhere"), "the parked circuit is told why");
            Assert.That(_client.ClosedCount, Is.EqualTo(1));
        }

        [Test]
        public void TheParkedCircuitClosingLeavesTheHeldAvatarUntilTheThirtySeconds()
        {
            Accept(5);
            int watcherKills = _watcherClient.KillsSent;

            _scene.RemoveClient(_client.AgentId);   // what the viewer's circuit closing does (LLClientView.CloseWorker)

            Assert.That(_scene.GetScenePresence(_client.AgentId), Is.SameAs(_rider), "the held avatar does not belong to that circuit");
            Assert.That(_rider.IsHeld, Is.True);
            Assert.That(_rider.ParkedClient, Is.Null);
            Assert.That(_vehicle.IsSeatedAnywhere(_client.AgentId), Is.True);
            Assert.That(_watcherClient.KillsSent, Is.EqualTo(watcherKills));

            PassTheDeadline();

            Assert.That(_scene.GetScenePresence(_client.AgentId), Is.Null, "the 30 s end it");
            Assert.That(_client.KickedEvenIfChildWith, Is.Null, "nothing is sent on a circuit that is gone");
        }

        // ---- the seat goes, or the rider stands (point 3) -----------------------------------------------------------------------------------

        [Test]
        public void ADeletedVehicleLeavesTheHeldAvatarStandingWhereItWasAndStillHeld()
        {
            Accept(5);
            Vector3 where = _rider.AbsolutePosition;

            _scene.DeleteSceneObject(_vehicle, false);

            Assert.That(_rider.IsHeld, Is.True, "until its viewer, the time-out or a login");
            Assert.That(_vehicle.IsSeatedAnywhere(_client.AgentId), Is.False);
            Assert.That(_rider.ScriptedControlCount, Is.EqualTo(0));
            Assert.That(_rider.AbsolutePosition.X, Is.EqualTo(where.X).Within(2.0), "it stands where the seat was");

            _rider.Update();
            Assert.That(Util.IsValidRegionXY(_rider.AbsolutePosition), Is.True, "kept inside the region");

            _client.RaiseCompleteMovement();
            Assert.That(_rider.IsChildAgent, Is.False);
            Assert.That(_rider.IsHeld, Is.False);
            Assert.That(_client.MovedIntoRegion, Is.EqualTo(1), "its viewer takes it over standing");
        }

        [Test]
        public void AnUnSitOfAHeldAvatarStandsItAsForAnyRider()
        {
            Accept(5);

            _rider.StandUp(false, true);

            Assert.That(_rider.IsHeld, Is.True);
            Assert.That(_vehicle.IsSeatedAnywhere(_client.AgentId), Is.False);
            Assert.That(_released, Is.EqualTo(1), "a stand gives the controls up for good, as for a seated avatar");
            Assert.That(_changedLink, Is.GreaterThan(0), "and the vehicle's scripts are told the link changed");
            Assert.That(_rider.ScriptedControlCount, Is.EqualTo(0));
        }


        // ---- the review of stage 1 ----------------------------------------------------------------------------------------------------------

        /// <summary>Makes the hold block at its start until <paramref name="release"/> is set; <paramref name="entered"/> is set when it got there.</summary>
        private void MakeTheHoldSlow(ManualResetEventSlim entered, ManualResetEventSlim release)
        {
            _rider.HoldMakingHook = () =>
            {
                entered.Set();
                release.Wait(TimeSpan.FromSeconds(10));
            };
        }

        [Test]
        public void ACancelAfterTheParkedCircuitClosedRemovesThePresenceItHasNoViewerToHandBackTo()
        {
            Accept(5);
            int roots = _scene.SceneGraph.GetRootAgentCount();
            _scene.RemoveClient(_client.AgentId);   // the parked circuit closes (an ack time-out)
            Assert.That(_rider.ParkedClient, Is.Null);

            Assert.That(_scene.IncomingCrossingCancel(_client.AgentId, _sender, Chain, 5), Is.EqualTo(CrossingAnswer.Removed));

            Assert.That(_scene.GetScenePresence(_client.AgentId), Is.Null, "nothing is left that would never be removed");
            Assert.That(_scene.SceneGraph.GetRootAgentCount(), Is.EqualTo(roots - 1), "counted out once");
            Assert.That(_vehicle.IsSeatedAnywhere(_client.AgentId), Is.False);
            Assert.That(_scene.IncomingCrossingQuery(_client.AgentId, _sender, Chain, 5), Is.EqualTo(CrossingAnswer.Unknown), "the region left keeps the avatar");
        }

        [Test]
        public void ACancelGivesTheViewerItsClientBackOnlyWhenTheAvatarIsAChildAgain()
        {
            Accept(5);
            IClientAPI clientWhileUnseated = null;
            _whileWithdrawing = () => clientWhileUnseated = _rider.ControllingClient;

            Assert.That(_scene.IncomingCrossingCancel(_client.AgentId, _sender, Chain, 5), Is.EqualTo(CrossingAnswer.Removed));

            Assert.That(_withdrawn, Is.EqualTo(1));
            Assert.That(clientWhileUnseated, Is.InstanceOf<HeldClient>(), "while the avatar leaves its seat, is killed and loses its attachments, its client is still the stand-in: nothing of it reaches the viewer");
            Assert.That(_rider.ControllingClient, Is.SameAs(_client), "and then the viewer's client is the child's");
            Assert.That(_rider.IsChildAgent, Is.True);
            Assert.That(_client.KillsSent, Is.EqualTo(0), "the viewer is never sent its own avatar's kill");
        }

        [Test]
        public void ACancelWhileTheHoldIsBeingMadeWaitsForItAndThenUndoesIt()
        {
            using ManualResetEventSlim entered = new ManualResetEventSlim(false);
            using ManualResetEventSlim release = new ManualResetEventSlim(false);
            MakeTheHoldSlow(entered, release);
            int roots = _scene.SceneGraph.GetRootAgentCount();

            System.Threading.Tasks.Task<ChildAgentUpdate2Response> accepting = System.Threading.Tasks.Task.Run(() => Accept(5));
            Assert.That(entered.Wait(TimeSpan.FromSeconds(5)), Is.True);
            System.Threading.Tasks.Task<CrossingAnswer> cancelling = System.Threading.Tasks.Task.Run(() => _scene.IncomingCrossingCancel(_client.AgentId, _sender, Chain, 5));

            Assert.That(cancelling.Wait(300), Is.False, "the cancel waits for the hold to be complete");
            release.Set();

            Assert.That(accepting.Wait(TimeSpan.FromSeconds(10)), Is.True);
            Assert.That(cancelling.Wait(TimeSpan.FromSeconds(10)), Is.True);
            Assert.That(cancelling.Result, Is.EqualTo(CrossingAnswer.Removed));
            Assert.That(_rider.IsHeld, Is.False);
            Assert.That(_rider.IsChildAgent, Is.True, "a child, not a root the hold finished making after the undo");
            Assert.That(_rider.ControllingClient, Is.SameAs(_client));
            Assert.That(_vehicle.IsSeatedAnywhere(_client.AgentId), Is.False);
            Assert.That(_scene.SceneGraph.GetRootAgentCount(), Is.EqualTo(roots));
        }

        [Test]
        public void AnEndWhileTheHoldIsBeingMadeWaitsForItAndThenRemovesTheAvatar()
        {
            using ManualResetEventSlim entered = new ManualResetEventSlim(false);
            using ManualResetEventSlim release = new ManualResetEventSlim(false);
            MakeTheHoldSlow(entered, release);
            int roots = _scene.SceneGraph.GetRootAgentCount();

            System.Threading.Tasks.Task<ChildAgentUpdate2Response> accepting = System.Threading.Tasks.Task.Run(() => Accept(5));
            Assert.That(entered.Wait(TimeSpan.FromSeconds(5)), Is.True);
            IClientAPI standIn = _rider.ControllingClient;
            Assert.That(standIn, Is.InstanceOf<HeldClient>());
            System.Threading.Tasks.Task ending = System.Threading.Tasks.Task.Run(() => standIn.Close());   // a local close of the held avatar

            Assert.That(ending.Wait(300), Is.False, "the end waits for the hold to be complete");
            release.Set();

            Assert.That(accepting.Wait(TimeSpan.FromSeconds(10)), Is.True);
            Assert.That(ending.Wait(TimeSpan.FromSeconds(10)), Is.True);
            Assert.That(_scene.GetScenePresence(_client.AgentId), Is.Null);
            Assert.That(_scene.SceneGraph.GetRootAgentCount(), Is.EqualTo(roots), "the root the hold made is counted out");
            Assert.That(_client.ClosedCount, Is.EqualTo(1));
        }

        [Test]
        public void TwoRemovalsAtOnceAtTheEndOfASessionRemoveTheAvatarOnce()
        {
            Accept(5);
            int roots = _scene.SceneGraph.GetRootAgentCount();
            bool once = false;
            _whileChangedLink = () =>
            {
                if (once) return;
                once = true;
                _scene.RemoveClient(_client.AgentId);   // the parked circuit's own close, in the middle of the end's removal
            };

            _rider.ControllingClient.Close();

            Assert.That(_scene.GetScenePresence(_client.AgentId), Is.Null);
            Assert.That(_scene.SceneGraph.GetRootAgentCount(), Is.EqualTo(roots - 1), "one end, one count");
        }

        [Test]
        public void AKickOfAHeldAvatarEndsItsSessionAtOnceSoNoTakeoverCanComeBetween()
        {
            Accept(5);

            _rider.ControllingClient.Kick("The grid manager kicked you out.");

            Assert.That(_scene.GetScenePresence(_client.AgentId), Is.Null, "ended with the kick, not at a close that may come after a takeover");
            Assert.That(_client.KickedEvenIfChildWith, Is.EqualTo("The grid manager kicked you out."), "the parked circuit is told");
            _client.RaiseCompleteMovement();
            Assert.That(_client.MovedIntoRegion, Is.EqualTo(0), "a CompleteAgentMovement after it takes nothing over");
        }

        [Test]
        public void AKickSentToTheStandInJustAfterTheTakeoverReachesTheViewer()
        {
            Accept(5);
            IClientAPI standIn = _rider.ControllingClient;   // read just before the takeover
            _client.RaiseCompleteMovement();

            standIn.Kick("The estate manager has kicked you");

            Assert.That(_client.KickedWith, Is.EqualTo("The estate manager has kicked you"), "the kick reaches the client that is the avatar's when it is sent");
        }

        [Test]
        public void ACancelAnnouncesNothingAndForgetsTheReportedLocationHere()
        {
            Accept(5);
            int madeChild = 0;
            List<UUID> forgotten = new List<UUID>();
            _scene.EventManager.OnMakeChildAgent += p => madeChild++;
            _scene.EventManager.OnForgetRootAgentScene += (agent, scene) => forgotten.Add(agent);

            _scene.IncomingCrossingCancel(_client.AgentId, _sender, Chain, 5);

            Assert.That(madeChild, Is.EqualTo(0), "no module was told of a root (no OnMakeRootAgent at the hold), so none is told of a child: nothing announces a leave");
            Assert.That(forgotten, Is.EqualTo(new[] { _client.AgentId }), "what recorded the location the hold reported forgets it");
        }

        [Test]
        public void AnInProcessCloseOfAHeldAvatarIsRefusedAsTheSameCloseOverTheWireIs()
        {
            Accept(5);
            Halcyon.Region.CoreModules.ServiceConnectors.Interregion.RESTInterregionComms comms = new Halcyon.Region.CoreModules.ServiceConnectors.Interregion.RESTInterregionComms();
            comms.Initialize_Unittest(_scene);

            Assert.That(comms.SendCloseAgent(_scene.RegionInfo.RegionHandle, _client.AgentId), Is.False, "a region of the same process closes a child agent only");
            Assert.That(_scene.IncomingCloseAgentFromRemote(_client.AgentId), Is.EqualTo(Scene.RemoteCloseResult.Refused));
            Assert.That(_rider.IsHeld, Is.True);
            Assert.That(_scene.GetScenePresence(_client.AgentId), Is.SameAs(_rider));
        }

        [Test]
        public void AnEstateKickOfAHeldAvatarEndsItsSessionAndTellsTheParkedCircuitWhy()
        {
            Accept(5);

            Assert.That(_scene.EstateKick(_client.AgentId, "The estate manager has kicked you"), Is.True);

            Assert.That(_scene.GetScenePresence(_client.AgentId), Is.Null);
            Assert.That(_client.KickedEvenIfChildWith, Is.EqualTo("The estate manager has kicked you"), "an end that is certain is told");
            Assert.That(_client.ClosedCount, Is.EqualTo(1));
        }

        [Test]
        public void AnEstateKickOfAHeldAvatarWhoseParkedCircuitClosedEndsItsSession()
        {
            Accept(5);
            _scene.RemoveClient(_client.AgentId);   // the parked circuit closed

            Assert.That(_scene.EstateKick(_client.AgentId, "The estate manager has kicked you"), Is.True);

            Assert.That(_scene.GetScenePresence(_client.AgentId), Is.Null);
        }

        [Test]
        public void AResidentBannedFromTheEstateDuringTheHoldDoesNotArriveAndItsSessionEnds()
        {
            _scene.Permissions.OnIsGod += (user, scene) => false;   // a test scene with no permissions module makes everyone a god
            Accept(5);
            _scene.RegionInfo.EstateSettings.AddBan(new EstateBan { BannedUserID = _client.AgentId, EstateID = _scene.RegionInfo.EstateSettings.EstateID });

            _client.RaiseCompleteMovement();
            WaitForTheSessionToEnd();

            Assert.That(_client.MovedIntoRegion, Is.EqualTo(0), "not taken over inside the estate");
            Assert.That(_scene.GetScenePresence(_client.AgentId), Is.Null);
            Assert.That(_client.KickedEvenIfChildWith, Is.Not.Null.And.Contains("banned"), "the parked circuit is told why");
        }

        [Test]
        public void AnEstateBanOrAParcelEjectEndsTheHeldSession()
        {
            Accept(5);

            Assert.That(_rider.EndHeldSessionWith("You have been banned from this estate."), Is.True);

            Assert.That(_scene.GetScenePresence(_client.AgentId), Is.Null);
            Assert.That(_client.KickedEvenIfChildWith, Is.EqualTo("You have been banned from this estate."));
            Assert.That(_watcher.EndHeldSessionWith("not held"), Is.False, "an avatar that is not held is left to the tools' own way");
        }

        [Test]
        public void ATeleportHomeOfAHeldAvatarIsDoneAtTheTakeover()
        {
            Accept(5);

            _scene.TeleportClientHome(_client.AgentId, _rider.ControllingClient);

            Assert.That(_rider.IsHeld, Is.True, "nothing to teleport until the viewer is there");
            Assert.That(_client.TeleportLocationStarts, Is.EqualTo(0));
            _client.RaiseCompleteMovement();
            WaitFor(() => _client.TeleportLocationStarts > 0);
            Assert.That(_client.TeleportLocationStarts, Is.EqualTo(1), "the viewer is sent home once it has taken the avatar over");
        }

        [Test]
        public void AFreezeOfAHeldAvatarHoldsAcrossTheTakeover()
        {
            Accept(5);
            UUID owner = UUID.Random();

            _rider.ControllingClient.FreezeMe(0, owner, "Parcel Owner");
            Assert.That(_client.Freezes, Is.Empty, "the viewer is not there yet");

            _client.RaiseCompleteMovement();

            Assert.That(_client.Freezes, Is.EqualTo(new[] { (0u, owner, "Parcel Owner") }), "frozen when it arrives");
        }

        [Test]
        public void AnUnfreezeDuringTheHoldLeavesNothingToApply()
        {
            Accept(5);
            UUID owner = UUID.Random();

            _rider.ControllingClient.FreezeMe(0, owner, "Parcel Owner");
            _rider.ControllingClient.FreezeMe(1, owner, "Parcel Owner");
            _client.RaiseCompleteMovement();

            Assert.That(_client.Freezes, Is.Empty, "unfrozen before it arrived");
        }

        [Test]
        public void TheCapIsFreedByATakeoverSoTheNextRideIsHeld()
        {
            Accept(5);
            Assert.That(_scene.HeldSlotsInUse, Is.EqualTo(1));
            _client.RaiseCompleteMovement();
            Assert.That(_scene.HeldSlotsInUse, Is.EqualTo(0), "a takeover frees its slot");

            Accept(5);
        }

        [Test]
        public void TheCapIsFreedByACancelAndByTheEndOfTheSession()
        {
            Accept(5);
            _scene.IncomingCrossingCancel(_client.AgentId, _sender, Chain, 5);
            Assert.That(_scene.HeldSlotsInUse, Is.EqualTo(0), "a cancel frees its slot");

            AgentData again = Ride(_client.AgentId, 6);
            again.AuthorityChain = Chain + 1;
            Assert.That(_scene.IncomingChildAgentDataUpdate2(again), Is.EqualTo(ChildAgentUpdate2Response.Ok));
            Assert.That(_scene.HeldSlotsInUse, Is.EqualTo(1));
            _rider.ControllingClient.Close();
            Assert.That(_scene.HeldSlotsInUse, Is.EqualTo(0), "the end of the session frees its slot");
        }

        [Test]
        public void AChildWhoseRemovalHasBegunIsNotHeldSoNothingIsLeftThatNoOneWillRemove()
        {
            Assert.That(_rider.ClaimRemoval(), Is.EqualTo(ScenePresence.RemovalClaim.Remove), "the child's own removal has begun");

            Accept(5);

            Assert.That(_rider.IsHeld, Is.False, "a hold made now would never be removed: the one removal is already under way");
            Assert.That(_scene.HeldSlotsInUse, Is.EqualTo(0));
        }

        // ---- A4's hold is still there until the held avatar crosses with its vehicle (ADR 0048 point 1; A8 stage 2) ---------------------------

        private int m_begun;

        private void AddEastNeighbour()
        {
            SimpleRegionInfo neighbour = new SimpleRegionInfo(1001, 1000, new IPEndPoint(IPAddress.Loopback, 9002), "127.0.0.1");
            FieldInfo field = typeof(SurroundingRegionManager).GetField("_knownNeighbors", BindingFlags.Instance | BindingFlags.NonPublic);
            Dictionary<ulong, KnownNeighborRegion> known = (Dictionary<ulong, KnownNeighborRegion>)field.GetValue(_scene.SurroundingRegions);
            lock (known)
                known[neighbour.RegionHandle] = new KnownNeighborRegion { RegionInfo = neighbour, LastPingReceivedOn = Util.GetLongTickCount() };
            m_begun = 0;
            _scene.EventManager.OnGroupBeginInTransit += group => Interlocked.Increment(ref m_begun);
        }

        [Test]
        public void AHeldRiderStillHoldsTheVehicleAtTheNextEdgeUntilItsSessionEnds()
        {
            AddEastNeighbour();
            Accept(5);
            Vector3 pastTheEdge = new Vector3(257f, 100f, 40f);

            _vehicle.SetAbsolutePosition(pastTheEdge, false);
            Assert.That(m_begun, Is.EqualTo(0), "a held avatar cannot cross yet: the vehicle does not start a crossing onward");
            Assert.That(_vehicle.ForcedBackCount, Is.EqualTo(1), "it is put back inside the edge");

            PassTheDeadline();
            Assert.That(_vehicle.IsSeatedAnywhere(_client.AgentId), Is.False, "the 30 s ended the session");

            _vehicle.SetAbsolutePosition(pastTheEdge, false);
            Assert.That(m_begun, Is.EqualTo(1), "and the vehicle goes on");
            for (int i = 0; i < 200 && _vehicle.InTransit; i++)
                Thread.Sleep(25);
        }
    }
}

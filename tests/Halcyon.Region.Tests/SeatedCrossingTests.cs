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
    /// A seated rider's crossing (ADR 0045 point 5, handoff brief 63c-4 item 1): a vehicle crosses first and its riders after it, and the region entered registers the rider on its seat and tells the object's scripts
    /// at the <b>acceptance</b> of the crossing's update (an epoch it acknowledged, the seat's object already here), so that the controls the region left forwards reach the vehicle's script as control events through the
    /// window, and not only from the viewer's arrival. The rider stays a child (no viewer is attached): the arrival watch, the tombstone, the cancel and the answer to the region left are as for any crossing with no
    /// character, and whatever the acceptance did is undone by a cancel, a time-out and a replacement.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class SeatedCrossingTests
    {
        private const uint AtPos = (uint)AgentManager.ControlFlags.AGENT_CONTROL_AT_POS;
        private const uint ControlForward = 1;   // ScriptControlled.CONTROL_FWD
        private const ulong Chain = ControlsTestKit.Chain;

        private Scene _scene;
        private MockClientAPI _client;
        private ScenePresence _rider;
        private SceneObjectGroup _vehicle;
        private SceneObjectPart _seat;
        private ulong _sender;
        private long _provisionalClock = 5_000;

        /// <summary>What the scripts of the vehicle were told: the object's part and the agent, each time the region said a crossed avatar is ready.</summary>
        private readonly List<(SceneObjectPart Part, UUID Agent)> _ready = new List<(SceneObjectPart, UUID)>();
        /// <summary>The control events the scripts that took controls were given: the agent, what is held and what changed.</summary>
        private readonly List<(UUID Item, UUID Agent, uint Held, uint Changed)> _controlEvents = new List<(UUID, UUID, uint, uint)>();
        private readonly UUID _script = UUID.Random();
        /// <summary>How often the scripts were told to let go of the controls for good (a stand), and to let go of them as the crossing left them (the undo of the acceptance).</summary>
        private int _released;
        private int _withdrawn;
        private int _changedLink;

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

            _client = new MockClientAPI { AgentId = UUID.Random(), Scene = _scene };
            _rider = ControlsTestKit.Present(_scene, _client, child: true);
            _rider.ProvisionalClock = () => Interlocked.Read(ref _provisionalClock);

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
            _scene.EventManager.OnScriptChangedEvent += (localId, change) => { if ((change & (uint)Changed.LINK) != 0) _changedLink++; };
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

        private void WithdrawControls(ScenePresence presence, SceneObjectPart part, TaskInventoryItem item, bool silent)
        {
            _withdrawn++;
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

        // ---- at the acceptance ---------------------------------------------------------------------------------------------------------

        [Test]
        public void AnAcceptedRiderIsOnItsSeatAndTheScriptsAreToldAtOnceAndItIsStillAChildWithNoCharacter()
        {
            Assert.That(Accept(5), Is.EqualTo(ChildAgentUpdate2Response.Ok));

            Assert.That(_ready, Has.Count.EqualTo(1), "the scripts' crossed-avatar handling ran at the acceptance, before any viewer arrived");
            Assert.That(_ready[0].Part, Is.SameAs(_seat));
            Assert.That(_ready[0].Agent, Is.EqualTo(_client.AgentId));
            Assert.That(_vehicle.IsSeatedAnywhere(_client.AgentId), Is.True, "the rider is on its seat");
            Assert.That(_rider.IsChildAgent, Is.True, "no viewer is attached: every viewer-facing question still sees a child");
            Assert.That(_rider.IsProvisionalRoot, Is.False, "no character: the object's physics carries a seated avatar");
            Assert.That(_rider.PhysicsActor, Is.Null);
            Assert.That(_vehicle.AvatarsToExpect, Is.EqualTo(1), "the rider has not arrived: the object still waits for it");
            Assert.That(_scene.IncomingCrossingQuery(_client.AgentId, _sender, Chain, 5), Is.EqualTo(CrossingAnswer.Provisional), "the region left is answered as for any crossing that runs no character");
        }

        [Test]
        public void AControlForwardedToAnAcceptedRiderIsAControlEventForTheScriptThatTookIt()
        {
            Accept(5);

            Assert.That(SendControls(1, AtPos), Is.EqualTo(ControlsOutcome.Delivered));
            Assert.That(_controlEvents, Has.Count.EqualTo(1), "the vehicle's script gets the driver's key through the window");
            Assert.That(_controlEvents[0].Item, Is.EqualTo(_script));
            Assert.That(_controlEvents[0].Agent, Is.EqualTo(_client.AgentId));
            Assert.That(_controlEvents[0].Held, Is.EqualTo(ControlForward));
            Assert.That(_controlEvents[0].Changed, Is.EqualTo(ControlForward));

            Assert.That(SendControls(2, 0), Is.EqualTo(ControlsOutcome.Delivered));
            Assert.That(_controlEvents, Has.Count.EqualTo(2));
            Assert.That(_controlEvents[1].Held, Is.EqualTo(0u), "and the key coming up");
            Assert.That(_controlEvents[1].Changed, Is.EqualTo(ControlForward));
        }

        [Test]
        public void ARiderWhoseSeatIsNotHereIsNotRegisteredAndTheRootDoesItAsBefore()
        {
            AgentData data = Ride(_client.AgentId, 5, seat: UUID.Random());
            Assert.That(_scene.IncomingChildAgentDataUpdate2(data), Is.EqualTo(ChildAgentUpdate2Response.Ok));

            Assert.That(_ready, Is.Empty);
            Assert.That(_vehicle.IsSeatedAnywhere(_client.AgentId), Is.False);
        }

        [Test]
        public void ACrossingTheRegionLeftDidNotAcknowledgeRegistersNothingAtTheAcceptance()
        {
            // a region of the previous minor sent no epoch: today's crossing, the root does everything (ADR 0047 point 7)
            Assert.That(_scene.IncomingChildAgentDataUpdate2(Ride(_client.AgentId, 0)), Is.EqualTo(ChildAgentUpdate2Response.Ok));

            Assert.That(_ready, Is.Empty);
            Assert.That(_vehicle.IsSeatedAnywhere(_client.AgentId), Is.False);
            Assert.That(SendControls(1, AtPos), Is.Not.EqualTo(ControlsOutcome.Delivered), "and nothing is forwarded to it");
            Assert.That(_controlEvents, Is.Empty);
        }

        [Test]
        public void ACrossingWhoseWindowCouldNotBeOpenedIsNotAcknowledgedAndRegistersNothing()
        {
            // as many windows open as the region allows: the epoch is not acknowledged (ADR 0045 point 7), the region left forwards nothing and rolls back as 10.0.x did, with no cancel and no query
            for (int i = 0; i < ControlsForwardingRules.WindowsPerRegion; i++)
            {
                MockClientAPI other = new MockClientAPI { AgentId = UUID.Random(), Scene = _scene };
                ScenePresence presence = ControlsTestKit.Present(_scene, other, child: true);
                Assert.That(presence.OpenIncomingControlsWindow(2), Is.True);
            }

            Accept(5);

            Assert.That(_ready, Is.Empty, "a crossing the region left was not told it took is not registered early: nobody would undo it");
            Assert.That(_vehicle.IsSeatedAnywhere(_client.AgentId), Is.False);
        }

        // ---- the root ------------------------------------------------------------------------------------------------------------------

        [Test]
        public void TheViewersArrivalDoesNotRegisterTheControlsAgainAndTheObjectCountsTheRider()
        {
            Accept(5);
            SendControls(1, AtPos);

            _rider.CompleteMovement();

            Assert.That(_rider.IsChildAgent, Is.False, "the viewer arrived");
            Assert.That(_ready, Has.Count.EqualTo(1), "the scripts were told once, at the acceptance");
            Assert.That(_vehicle.IsSeatedAnywhere(_client.AgentId), Is.True);
            Assert.That(_vehicle.AvatarsToExpect, Is.EqualTo(0), "the root counts the rider arrived, as it always did");
            Assert.That(_scene.IncomingCrossingQuery(_client.AgentId, _sender, Chain, 5), Is.EqualTo(CrossingAnswer.Root));

            // the registration made at the acceptance is the one the root has: its controls still reach the script
            _rider.HandleAgentUpdate(_client, new AgentUpdateArgs { AgentID = _client.AgentId, ControlFlags = 0, BodyRotation = Quaternion.Identity, HeadRotation = Quaternion.Identity, Far = 64f, CameraAtAxis = Vector3.UnitX, CameraLeftAxis = Vector3.UnitY, CameraUpAxis = Vector3.UnitZ });
            Assert.That(_controlEvents[^1].Held, Is.EqualTo(0u));
        }

        // ---- undone ----------------------------------------------------------------------------------------------------------------------

        private void AssertNothingIsLeftOfTheRidersRegistration()
        {
            Assert.That(_vehicle.IsSeatedAnywhere(_client.AgentId), Is.False, "the rider is not on the seat");
            Assert.That(_seat.NumAvatarsSeated, Is.EqualTo(0), "nor on the part");
            Assert.That(_rider.ScriptedControlCount, Is.EqualTo(0), "no script holds the controls of an avatar that is not here");
            int before = _controlEvents.Count;
            _rider.SendControlToScripts(AtPos);
            Assert.That(_controlEvents.Count, Is.EqualTo(before), "and a key reaches no script");
        }

        [Test]
        public void ACancelUndoesTheSeatAndTheControlsAndKeepsTheChildAndTheTombstone()
        {
            Accept(5);
            Assert.That(_rider.ScriptedControlCount, Is.EqualTo(1));

            Assert.That(_scene.IncomingCrossingCancel(_client.AgentId, _sender, Chain, 5), Is.EqualTo(CrossingAnswer.Nothing));

            AssertNothingIsLeftOfTheRidersRegistration();
            Assert.That(_withdrawn, Is.EqualTo(1), "the script let go of the controls as the crossing left them");
            Assert.That(_released, Is.EqualTo(0), "and did not give up its permission or the controls in its state: a later arrival of the same ride takes them again (ADR 0047 point 7)");
            Assert.That(_changedLink, Is.EqualTo(0), "the rider was never announced, so nothing is announced when it goes");
            Assert.That(_rider.IsChildAgent, Is.True);
            Assert.That(_scene.IncomingCrossingQuery(_client.AgentId, _sender, Chain, 5), Is.EqualTo(CrossingAnswer.Unknown), "the region left may take the avatar back");
            _rider.CompleteMovement();
            Assert.That(_rider.IsChildAgent, Is.True, "and a late arrival of that crossing is refused: no second root");
            Assert.That(_ready, Has.Count.EqualTo(1), "no script was told of a rider that was not there");
        }

        [Test]
        public void ATimeOutUndoesTheSeatAndTheControlsAndAnswersUnknown()
        {
            Accept(5);
            Interlocked.Add(ref _provisionalClock, (long)ProvisionalRules.Timeout.TotalMilliseconds - 1_000);
            _rider.Update();
            Assert.That(_vehicle.IsSeatedAnywhere(_client.AgentId), Is.True, "a second before the time-out");
            Assert.That(_scene.IncomingCrossingQuery(_client.AgentId, _sender, Chain, 5), Is.EqualTo(CrossingAnswer.Provisional));

            Interlocked.Add(ref _provisionalClock, 1_001);
            _rider.Update();

            AssertNothingIsLeftOfTheRidersRegistration();
            Assert.That(_scene.IncomingCrossingQuery(_client.AgentId, _sender, Chain, 5), Is.EqualTo(CrossingAnswer.Unknown));
            _rider.CompleteMovement();
            Assert.That(_rider.IsChildAgent, Is.True, "the late arrival is refused");
        }

        [Test]
        public void ACancelBeforeTheUpdateRegistersNothingAndTheLateUpdateIsRefused()
        {
            Assert.That(_scene.IncomingCrossingCancel(_client.AgentId, _sender, Chain, 5), Is.EqualTo(CrossingAnswer.Recorded));

            Assert.That(Accept(5), Is.EqualTo(ChildAgentUpdate2Response.AccessDenied));
            Assert.That(_ready, Is.Empty);
            Assert.That(_vehicle.IsSeatedAnywhere(_client.AgentId), Is.False);
        }

        [Test]
        public void ARetryWithAHigherEpochKeepsTheOneRegistrationAndTheNewWatch()
        {
            Accept(5);
            Assert.That(Accept(6), Is.EqualTo(ChildAgentUpdate2Response.Ok));

            Assert.That(_ready, Has.Count.EqualTo(1), "the scripts are told once for one ride");
            Assert.That(_rider.ScriptedControlCount, Is.EqualTo(1));
            Interlocked.Add(ref _provisionalClock, 25_000);
            Assert.That(Accept(7), Is.EqualTo(ChildAgentUpdate2Response.Ok));
            Interlocked.Add(ref _provisionalClock, 25_000);
            _rider.Update();
            Assert.That(_vehicle.IsSeatedAnywhere(_client.AgentId), Is.True, "30 s from the last try, not the first");
            Assert.That(SendControls(1, AtPos, epoch: 7), Is.EqualTo(ControlsOutcome.Delivered));
        }

        [Test]
        public void ATeleportOrACrossingThatIsNotARideUndoesWhatAnEarlierRideRegistered()
        {
            Accept(5);

            AgentData teleport = ControlsTestKit.CrossingUpdate(_client.AgentId, _sender, 6, AgentLocomotionFlags.Teleport);
            teleport.Position = new Vector3(128f, 100f, 31f);
            teleport.SerializedAttachments = null;
            Assert.That(_scene.IncomingChildAgentDataUpdate2(teleport), Is.EqualTo(ChildAgentUpdate2Response.Ok));

            AssertNothingIsLeftOfTheRidersRegistration();
        }

        [Test]
        public void ARiderThatLeavesIsNotLeftOnTheSeatBytheRegionsCloseAndNothingIsAnnounced()
        {
            Accept(5);

            _scene.RemoveClient(_client.AgentId);

            Assert.That(_vehicle.IsSeatedAnywhere(_client.AgentId), Is.False, "the region's own close of a child takes it off the seat");
            Assert.That(_seat.NumAvatarsSeated, Is.EqualTo(0));
            Assert.That(_changedLink, Is.EqualTo(0), "the rider was never announced to the vehicle's scripts as seated, so its going is not either");
        }

        // ---- the vehicle goes away while the rider waits (review 63c-4, item 1) -------------------------------------------------------------

        private void AssertAChildWithNoBodyNoSeatAndNoControls()
        {
            Assert.That(_rider.IsChildAgent, Is.True);
            Assert.That(_rider.PhysicsActor, Is.Null, "a child has no physics body: a stand must not give one to a rider whose vehicle is gone");
            Assert.That(_rider.IsSeatedByAcceptance, Is.False, "the registration of the acceptance is gone with the vehicle");
            Assert.That(_rider.ScriptedControlCount, Is.EqualTo(0), "no script holds the controls of the rider");
            Assert.That(_vehicle.IsSeatedAnywhere(_client.AgentId), Is.False);
        }

        [Test]
        public void ADeletedVehicleLeavesTheWaitingRiderAChildWithNoBodyNoSeatAndNoControls()
        {
            Accept(5);

            _scene.DeleteSceneObject(_vehicle, false);

            AssertAChildWithNoBodyNoSeatAndNoControls();
            Assert.That(_withdrawn, Is.EqualTo(1));
            Assert.That(_scene.IncomingCrossingCancel(_client.AgentId, _sender, Chain, 5), Is.EqualTo(CrossingAnswer.Nothing), "a cancel that follows has nothing more to undo");
            AssertAChildWithNoBodyNoSeatAndNoControls();
        }

        [Test]
        public void AVehicleTakenIntoInventoryOrReturnedLeavesTheWaitingRiderTheSameWay()
        {
            Accept(5);

            _vehicle.DeleteGroup(false);   // what a take into inventory or a return of the object does first (AsyncSceneObjectGroupDeleter)

            AssertAChildWithNoBodyNoSeatAndNoControls();
            Assert.That(_withdrawn, Is.EqualTo(1));
        }

        [Test]
        public void TheRidersArrivalAfterTheVehicleWasDeletedIsAStandingRootNotASeatedOne()
        {
            Accept(5);
            _scene.DeleteSceneObject(_vehicle, false);

            _rider.CompleteMovement();

            Assert.That(_rider.IsChildAgent, Is.False, "the viewer arrived");
            Assert.That(_rider.ScriptedControlCount, Is.EqualTo(0));
            Assert.That(_rider.IsSeatedByAcceptance, Is.False);
            Assert.That(_ready, Has.Count.EqualTo(1), "no second ready event for a vehicle that is gone");
            Assert.That(_rider.AbsolutePosition.X, Is.InRange(0f, 256f).And.Not.EqualTo(0f), "it stands where the vehicle was, not at the corner of the region");
        }

        // ---- an unsit of a waiting rider sticks (review 63c-4, item 2) ---------------------------------------------------------------------

        [Test]
        public void AnUnSitOfAWaitingRiderIsHonouredAndTheArrivalStandsInsteadOfSeatingItAgain()
        {
            Accept(5);
            Vector3 where = _rider.AbsolutePosition;

            _rider.StandUp(false, true);

            Assert.That(_vehicle.IsSeatedAnywhere(_client.AgentId), Is.False, "off the seat");
            Assert.That(_rider.IsSeatedByAcceptance, Is.False);
            Assert.That(_rider.ScriptedControlCount, Is.EqualTo(0));
            Assert.That(_released, Is.EqualTo(1), "a stand gives the controls up for good, as for a seated avatar");
            Assert.That(_changedLink, Is.GreaterThan(0), "and the vehicle's scripts are told the link changed, as an unsit of a seated avatar does");
            Assert.That(_rider.IsChildAgent, Is.True);
            Assert.That(_rider.PhysicsActor, Is.Null, "still a child: no body");
            Assert.That(_rider.AbsolutePosition.X, Is.EqualTo(where.X).Within(1.0), "and the position is the world position it had, not an offset in the seat");

            _rider.CompleteMovement();

            Assert.That(_rider.IsChildAgent, Is.False);
            Assert.That(_vehicle.IsSeatedAnywhere(_client.AgentId), Is.False, "the arrival does not seat it again");
            Assert.That(_ready, Has.Count.EqualTo(1), "and there is no second ready event");
            Assert.That(_rider.ScriptedControlCount, Is.EqualTo(0), "with no controls");
        }

        [Test]
        public void AStandOfARiderWhoseCrossingWasNotAcknowledgedChangesNothingAndTheArrivalSeatsItAsBefore()
        {
            // a region of the previous minor sent no epoch: today's crossing (ADR 0047 point 7), where a stand of the child did nothing and the arrival seated it (re-verify of 63c-4, finding C)
            Assert.That(_scene.IncomingChildAgentDataUpdate2(Ride(_client.AgentId, 0)), Is.EqualTo(ChildAgentUpdate2Response.Ok));
            Assert.That(_rider.IsSeatedByAcceptance, Is.False);

            _rider.StandUp(false, true);
            _rider.CompleteMovement();

            Assert.That(_rider.IsChildAgent, Is.False);
            Assert.That(_vehicle.IsSeatedAnywhere(_client.AgentId), Is.True, "the arrival seats it, as 10.0.x did");
        }

        [Test]
        public void TheArrivalOfARiderWhoseSeatRequestIsGoneDropsWhateverControlsWereLeft()
        {
            Accept(5);
            // a registration that outlived the seat request (the state this rule guards against: a root that arrives standing must hold nobody's controls)
            typeof(ScenePresence).GetField("m_requestedSitTargetID", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(_rider, 0u);
            typeof(ScenePresence).GetField("m_requestedSitTargetUUID", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(_rider, UUID.Zero);

            _rider.CompleteMovement();

            Assert.That(_rider.IsChildAgent, Is.False);
            Assert.That(_rider.ScriptedControlCount, Is.EqualTo(0));
            Assert.That(_rider.IsSeatedByAcceptance, Is.False);
        }

        // ---- the waiting rider holds the vehicle at the next edge (review 63c-4, item 5 and 7) --------------------------------------------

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
        public void AWaitingRiderHoldsTheVehicleAtTheNextEdgeUntilTheWatchTakesItOffTheSeat()
        {
            AddEastNeighbour();
            Accept(5);
            Vector3 pastTheEdge = new Vector3(257f, 100f, 40f);

            _vehicle.SetAbsolutePosition(pastTheEdge, false);
            Assert.That(m_begun, Is.EqualTo(0), "a rider whose viewer has not arrived cannot leave: the vehicle does not start a crossing onward");
            Assert.That(_vehicle.ForcedBackCount, Is.EqualTo(1), "it is put back inside the edge");

            Interlocked.Add(ref _provisionalClock, (long)ProvisionalRules.Timeout.TotalMilliseconds + 1);
            _rider.Update();
            Assert.That(_vehicle.IsSeatedAnywhere(_client.AgentId), Is.False, "the 30 s watch took the rider off the seat");

            _vehicle.SetAbsolutePosition(pastTheEdge, false);
            Assert.That(m_begun, Is.EqualTo(1), "and the vehicle goes on");
            for (int i = 0; i < 200 && _vehicle.InTransit; i++)
                Thread.Sleep(25);
        }

        // ---- the rider's local id, through a real arrival (review 63c-4, item 7) -------------------------------------------------------------

        [Test]
        public void TheSeatAndTheVehicleKnowTheRiderByTheLocalIdOfTheRootAfterARealArrival()
        {
            Accept(5);
            uint childId = _rider.LocalId;

            _rider.CompleteMovement();

            Assert.That(_rider.IsChildAgent, Is.False);
            uint rootId = _rider.LocalId;
            Assert.That(rootId, Is.Not.EqualTo(childId), "a root takes a new local id");
            AvatarPartsCollection onThePart = (AvatarPartsCollection)typeof(SceneObjectPart).GetField("m_seatedAvatars", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(_seat);
            AvatarPartsCollection onTheGroup = (AvatarPartsCollection)typeof(SceneObjectGroup).GetField("m_childAvatars", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(_vehicle);
            Assert.That(onThePart.FindPartByLocalId(rootId), Is.SameAs(_rider), "the part finds the rider by its new id");
            Assert.That(onTheGroup.FindPartByLocalId(rootId), Is.SameAs(_rider), "and so does the group");
            Assert.That(onThePart.FindPartByLocalId(childId), Is.Null, "the old id names nobody");
            Assert.That(onTheGroup.FindPartByLocalId(childId), Is.Null);
        }

        [Test]
        public void TheSeatKnowsTheRiderByTheNewLocalIdOfTheRoot()
        {
            AvatarPartsCollection seated = new AvatarPartsCollection();
            uint childId = _rider.LocalId;
            seated.AddAvatar(_rider);
            Assert.That(seated.FindPartByLocalId(childId), Is.SameAs(_rider));

            _rider.LocalId = childId + 7;   // what a child becoming a root takes
            seated.ChangeLocalId(_rider, childId);

            Assert.That(seated.FindPartByLocalId(childId), Is.Null, "the old id names nobody");
            Assert.That(seated.FindPartByLocalId(childId + 7), Is.SameAs(_rider));
            Assert.That(seated.RemoveAvatar(_rider), Is.True);
            Assert.That(seated.FindPartByLocalId(childId + 7), Is.Null, "and nothing of it is left behind");
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.Framework;
using Halcyon.Framework.Communications.Messages;
using Halcyon.Physics;
using Halcyon.Region.Framework.AvatarTransit.SendStates;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// An avatar on foot whose viewer is late, through several regions (ADR 0048 point 12; A8 stage 5): a provisional root that reaches a border after the crossing into its region is committed, and a standing held
    /// avatar that reaches one, cross on alone as a held avatar (<c>POST /agent2/&lt;agent&gt;/&lt;handle&gt;/held</c>, here the same call through the in-process comms), and the takeover, the redirect, the user server's list
    /// and the end at the 30 s are the ride's. The region left (<c>west</c>) is a fake that answers the rider query as the region that committed, or did not, does.
    /// </summary>
    public partial class HeldRideTests
    {
        private long _physicsClock = 1_000_000;
        private uint _frame = 1;
        private bool _committed = true;
        private bool _regionLeftSilent;
        private int _queriesOfTheRegionLeft;
        private readonly List<HeldRiderEntry> _entriesSent = new List<HeldRiderEntry>();

        private void Step(Scene scene, int frames)
        {
            using (ManualResetEventSlim done = new ManualResetEventSlim())
            {
                ((JoltScene)scene.PhysicsScene).QueueCommand(new Halcyon.Physics.Commands.GenericSyncCmd(physics =>
                {
                    for (int i = 0; i < frames; i++)
                    {
                        Interlocked.Add(ref _physicsClock, JoltScene.TIMESTEP);
                        physics.Simulate(JoltScene.TIMESTEP_IN_SECONDS, JoltScene.TIMESTEP, _frame++, false);
                    }
                    done.Set();
                }));
                Assert.That(done.Wait(30000), Is.True, "the physics steps did not run");
            }
        }

        private AgentData OnFootUpdate(UUID agent, ulong from, uint epoch, Vector3 position, Vector3 velocity)
        {
            AgentData data = ControlsTestKit.CrossingUpdate(agent, from, epoch, AgentLocomotionFlags.Crossing, AtPos);
            data.Position = position;
            data.Velocity = velocity;
            data.Appearance = new AvatarAppearance(UUID.Zero, null, null, AvatarAppearance.GetDefaultVisualParams());
            data.SerializedAttachments = null;
            data.AgentDataCreatedOn = _rider.CrossingClock();
            return data;
        }

        /// <summary>The scenes of a walker's way: the first one is <c>_scene</c> (the walker's child is <c>_rider</c>); each knows the others, and the region left behind the first is the fake that answers the rider query.</summary>
        private Scene[] TheWalkersRegions(int others = 1)
        {
            JoinTheComms();
            List<Scene> scenes = new List<Scene> { _scene };
            for (int i = 0; i < others; i++)
                scenes.Add(AddRegion((uint)(1001 + i)));
            TheRegionsKnowEachOther(scenes.ToArray());
            _scene.RiderQuerySender = (handle, agent, session, hops) =>
            {
                if (handle == _sender)
                {
                    Interlocked.Increment(ref _queriesOfTheRegionLeft);
                    if (_regionLeftSilent)
                        return Task.FromResult((0, (string)null));
                    return Task.FromResult((200, _committed ? RiderAnswer.NotHere.ToBody() : RiderAnswer.HeldHere.ToBody()));
                }
                Scene target = scenes.First(s => s.RegionInfo.RegionHandle == handle);
                return _local.SendRiderQuery(InfoOf(target), agent, session, hops);
            };
            _scene.HeldPresenceFactory = (entry, standIn) => PresentStandIn(_scene, standIn, entry);
            ((JoltScene)_scene.PhysicsScene).CharacterClock = () => (ulong)Interlocked.Read(ref _physicsClock);
            return scenes.ToArray();
        }

        /// <summary>The first region's presence of the walker takes the crossing from the west as a provisional root, in the middle of the region and walking east.</summary>
        private void TheWalkerArrivesProvisionally(uint epoch = 5)
        {
            Vector3 position = new Vector3(250f, 128f, (float)_scene.Heightmap[250, 128] + 1.5f);
            Assert.That(_scene.IncomingChildAgentDataUpdate2(OnFootUpdate(_client.AgentId, _sender, epoch, position, new Vector3(4f, 0f, 0f))), Is.EqualTo(ChildAgentUpdate2Response.Ok));
            Assert.That(_rider.IsProvisionalRoot, Is.True);
            _rider.RegisterToEvents();   // a presence made for a test has not hooked the viewer's events
        }

        /// <summary>The character is past the east edge, as the physics leaves it in the frame it crosses; one heartbeat is run.</summary>
        private void TheWalkerReachesTheEastEdge(ScenePresence presence, Scene scene)
        {
            Vector3 at = presence.PhysicsActor.Position;
            presence.PhysicsActor.Position = new Vector3(256.4f, 128f, at.Z);
            Step(scene, 1);
            presence.Update();
        }

        private void AnotherSecond()
        {
            Interlocked.Add(ref _provisionalClock, 1_001);
        }

        private void RecordTheEntriesSent(Scene scene, Func<SimpleRegionInfo, HeldRiderEntry, Task<HeldAvatarReply>> inner = null)
        {
            scene.HeldAvatarSender = (target, entry) =>
            {
                lock (_entriesSent)
                    _entriesSent.Add(entry);
                return inner != null ? inner(target, entry) : _local.SendHeldAvatar(target, entry);
            };
        }

        private int EntriesSent { get { lock (_entriesSent) return _entriesSent.Count; } }

        private static HeldRiderEntry StandingEntry(UUID agent, UUID session, ulong from, uint epoch, Vector3 position, Vector3 velocity, TimeSpan? left = null)
        {
            AgentData state = ControlsTestKit.CrossingUpdate(agent, from, epoch, AgentLocomotionFlags.Crossing, 0);
            state.Position = position;
            state.Velocity = velocity;
            state.SessionID = session;
            state.SerializedAttachments = null;
            state.Appearance = new AvatarAppearance(UUID.Zero, null, null, AvatarAppearance.GetDefaultVisualParams());
            return new HeldRiderEntry
            {
                AgentId = agent, SessionId = session, SeatPart = UUID.Zero, State = state, TimeLeft = left ?? HeldRules.Timeout,
                Circuit = new AgentCircuitData { AgentID = agent, SessionID = session, SecureSessionID = UUID.Random(), CircuitCode = 77, FirstName = "Walker", LastName = "Test", CapsPath = "caps-" + Guid.NewGuid().ToString("N"), child = false },
            };
        }

        // ---- a provisional root at a border (point 12, first bullet) -------------------------------------------------------------------------

        [Test]
        public void AProvisionalRootThatReachesABorderAfterTheCrossingWasCommittedCrossesOnAloneAndIsHeldStandingInTheNextRegion()
        {
            Scene east = TheWalkersRegions()[1];
            RecordTheEntriesSent(_scene);
            TheWalkerArrivesProvisionally();
            Step(_scene, 2);
            Vector3 velocity = _rider.PhysicsActor.Velocity;

            TheWalkerReachesTheEastEdge(_rider, _scene);
            WaitFor(() => _rider.PassedOn);

            ScenePresence atEast = east.GetScenePresence(_client.AgentId);
            Assert.That(atEast, Is.Not.Null);
            Assert.That(atEast.IsHeld, Is.True, "held in the region it crossed into");
            Assert.That(atEast.IsChildAgent, Is.False, "a root there, with the region's stand-in for a client");
            Assert.That(atEast.AbsolutePosition.X, Is.EqualTo(0.4f).Within(1.0f), "it enters at the border it reached");
            Assert.That(atEast.AbsolutePosition.Y, Is.EqualTo(128f).Within(1.0f));
            Assert.That(_entriesSent.Single().State.Velocity.X, Is.GreaterThan(0f).And.EqualTo(velocity.X).Within(2f), "with the velocity it had");
            Assert.That(_entriesSent.Single().SeatPart, Is.EqualTo(UUID.Zero), "no vehicle, no seat");
            Assert.That(east.HeldSlotsInUse, Is.EqualTo(1));
            Assert.That(_rider.PassedOn, Is.True, "this region keeps the viewer's circuit and a pointer, not a root");
            Assert.That(_rider.IsChildAgent, Is.True);
            Assert.That(_rider.PhysicsActor, Is.Null, "its character is gone");
            Assert.That(_rider.IsProvisionalRoot, Is.False);
            Assert.That(_scene.StatsReporter.Measurements.ProvisionalTotal(ProvisionalOutcome.PassedOn), Is.EqualTo(1));
        }

        [Test]
        public void TheRegionLeftsQueryOfTheCrossingIsAnsweredSupersededAfterTheAvatarWentOnAndNeverUnknown()
        {
            TheWalkersRegions();
            TheWalkerArrivesProvisionally();
            Step(_scene, 2);
            TheWalkerReachesTheEastEdge(_rider, _scene);
            WaitFor(() => _rider.PassedOn);

            Assert.That(_rider.QueryCrossing(_sender, Chain, 5), Is.EqualTo(CrossingAnswer.Superseded), "the crossing was taken: never taken back");
            Assert.That(_rider.IsCrossingCancelled(Chain, 5, _sender), Is.False, "no tombstone: it would be answered unknown");
            Assert.That(_rider.CancelCrossing(_sender, Chain, 5), Is.Not.EqualTo(CrossingAnswer.Removed), "there is nothing here to remove");
            Assert.That(_rider.QueryCrossing(_sender, Chain, 5), Is.EqualTo(CrossingAnswer.Superseded), "and a late cancel changes no answer");
        }

        [Test]
        public void TheForwardPointerOfAWalkerNamesTheNextRegionThePathItRegisteredAndWhatWasTakenAndSent()
        {
            Scene east = TheWalkersRegions()[1];
            TheWalkerArrivesProvisionally();
            Step(_scene, 2);
            TheWalkerReachesTheEastEdge(_rider, _scene);
            WaitFor(() => _rider.PassedOn);

            ForwardPointer pointer = _scene.ForwardPointers.Find(_client.AgentId, _client.SessionId);
            Assert.That(pointer, Is.Not.Null);
            Assert.That(pointer.NextHandle, Is.EqualTo(east.RegionInfo.RegionHandle));
            Assert.That(pointer.NextPath, Is.EqualTo(CapsPathOf(east.GetScenePresence(_client.AgentId))));
            Assert.That(pointer.ReceivedFrom, Is.EqualTo(_sender));
            Assert.That(pointer.ReceivedEpoch, Is.EqualTo(5u));
            Assert.That(pointer.SentEpoch, Is.EqualTo(6u), "one more than the epoch it took, as a ride's pass-on sends");
            Assert.That(pointer.Incoming, Is.Null, "nothing reaches a held avatar on foot: no controls are relayed");
            Assert.That(_scene.IncomingRiderQuery(_client.AgentId, _client.SessionId, 0).Where, Is.EqualTo(RiderWhere.Passed));
        }

        [Test]
        public void ABorderBeforeTheCrossingIsCommittedKeepsTheAvatarInsideAndTheRegionLeftIsAskedAgain()
        {
            Scene east = TheWalkersRegions()[1];
            RecordTheEntriesSent(_scene);
            _committed = false;   // the region left may still take the avatar back
            TheWalkerArrivesProvisionally();
            Step(_scene, 2);

            TheWalkerReachesTheEastEdge(_rider, _scene);
            WaitFor(() => _queriesOfTheRegionLeft > 0);
            Settle();

            Assert.That(EntriesSent, Is.EqualTo(0), "nothing is sent before the commit");
            Assert.That(east.GetScenePresence(_client.AgentId), Is.Null);
            Assert.That(_rider.IsProvisionalRoot, Is.True, "kept inside, as today");
            Assert.That(_rider.PassedOn, Is.False);

            _committed = true;   // the viewer was told to cross
            AnotherSecond();
            _rider.Update();
            WaitFor(() => _rider.PassedOn);

            Assert.That(_rider.PassedOn, Is.True, "asked again, and gone on");
            Assert.That(east.GetScenePresence(_client.AgentId)?.IsHeld, Is.True);
        }

        [Test]
        public void ARegionLeftThatDoesNotAnswerTheQueryIsNotTakenForCommittedAndTheAvatarStaysInside()
        {
            Scene east = TheWalkersRegions()[1];
            RecordTheEntriesSent(_scene);
            _regionLeftSilent = true;
            TheWalkerArrivesProvisionally();
            Step(_scene, 2);

            TheWalkerReachesTheEastEdge(_rider, _scene);
            WaitFor(() => _queriesOfTheRegionLeft > 0);
            Settle();

            Assert.That(EntriesSent, Is.EqualTo(0));
            Assert.That(east.GetScenePresence(_client.AgentId), Is.Null);
            Assert.That(_rider.IsProvisionalRoot, Is.True);
        }

        [Test]
        public void ANeighbourThatRefusesTheAvatarLeavesItKeptInsideAndItsViewersArrivalMakesItARootAsToday()
        {
            Scene east = TheWalkersRegions()[1];
            RecordTheEntriesSent(_scene);
            for (int i = 0; i < HeldRules.PerRegion; i++)
                Assert.That(east.TryReserveHeldSlot(), Is.True);   // the cap of held avatars is reached there
            TheWalkerArrivesProvisionally();
            Step(_scene, 2);

            TheWalkerReachesTheEastEdge(_rider, _scene);
            WaitFor(() => EntriesSent > 0);
            Settle();

            Assert.That(EntriesSent, Is.EqualTo(1));
            Assert.That(east.GetScenePresence(_client.AgentId), Is.Null, "not held there, and no presence made for the entry");
            Assert.That(_rider.IsProvisionalRoot, Is.True, "kept inside the region it is in");
            Assert.That(_rider.PassedOn, Is.False);
            Assert.That(_rider.PhysicsActor, Is.Not.Null);
            Assert.That(_rider.QueryCrossing(_sender, Chain, 5), Is.EqualTo(CrossingAnswer.Provisional), "the region left's crossing is as it was");

            _client.RaiseCompleteMovement();
            Assert.That(_rider.IsChildAgent, Is.False, "the viewer's arrival makes the root as before");
        }

        [Test]
        public void ARefusedAvatarIsOfferedAgainAfterAWhileAndNotOnEveryHeartbeat()
        {
            Scene east = TheWalkersRegions()[1];
            RecordTheEntriesSent(_scene, (target, entry) => Task.FromResult(new HeldAvatarReply { Status = 200, Taken = false }));
            TheWalkerArrivesProvisionally();
            Step(_scene, 2);

            TheWalkerReachesTheEastEdge(_rider, _scene);
            WaitFor(() => EntriesSent == 1);
            for (int i = 0; i < 5; i++)
                _rider.Update();
            Settle();
            Assert.That(EntriesSent, Is.EqualTo(1), "not at every heartbeat");

            Interlocked.Add(ref _provisionalClock, 6_000);
            TheWalkerReachesTheEastEdge(_rider, _scene);
            WaitFor(() => EntriesSent == 2);
            Assert.That(EntriesSent, Is.EqualTo(2), "after the pause");
            Assert.That(east.GetScenePresence(_client.AgentId), Is.Null);
        }

        [Test]
        public void ANeighbourOfThePreviousMinorThatHasNoRouteIsAskedOnceAMinuteAndTheAvatarStaysInside()
        {
            Scene east = TheWalkersRegions()[1];
            RecordTheEntriesSent(_scene, (target, entry) => Task.FromResult(new HeldAvatarReply { Status = 404 }));
            TheWalkerArrivesProvisionally();
            Step(_scene, 2);

            TheWalkerReachesTheEastEdge(_rider, _scene);
            WaitFor(() => EntriesSent == 1);
            Settle();
            Interlocked.Add(ref _provisionalClock, 6_000);
            TheWalkerReachesTheEastEdge(_rider, _scene);
            Settle();

            Assert.That(EntriesSent, Is.EqualTo(1), "a region with no such route is left alone for a minute");
            Assert.That(_scene.HasNoHeldAvatarRoute(east.RegionInfo.RegionHandle), Is.True);
            Assert.That(_rider.IsProvisionalRoot, Is.True);
        }

        [Test]
        public void AnEdgeWithNoRegionBeyondItKeepsTheAvatarInsideAndSendsNothing()
        {
            TheWalkersRegions();
            RecordTheEntriesSent(_scene);
            TheWalkerArrivesProvisionally();
            Step(_scene, 2);
            Vector3 at = _rider.PhysicsActor.Position;
            _rider.PhysicsActor.Position = new Vector3(at.X, -0.4f, at.Z);   // south: nothing is there
            Step(_scene, 1);

            _rider.Update();
            Settle();

            Assert.That(EntriesSent, Is.EqualTo(0));
            Assert.That(_rider.IsProvisionalRoot, Is.True);
            Assert.That(_rider.PhysicsActor.Position.Y, Is.GreaterThanOrEqualTo(0f), "kept inside");
        }

        [Test]
        public void AViewerThatArrivesAfterTheAvatarWentOnIsSentOnAlongTheForwardPointerAndTheRegionMakesNoRoot()
        {
            Scene east = TheWalkersRegions()[1];
            TheWalkerArrivesProvisionally();
            Step(_scene, 2);
            TheWalkerReachesTheEastEdge(_rider, _scene);
            WaitFor(() => _rider.PassedOn);
            RecordingEventQueue queue = QueueOf(_scene);
            int moved = _client.MovedIntoRegion;

            _client.RaiseCompleteMovement();
            WaitFor(() => queue.Finished.Count > 0);

            Assert.That(queue.Finished, Has.Count.EqualTo(1));
            Assert.That(queue.Finished[0].Handle, Is.EqualTo(east.RegionInfo.RegionHandle), "to the region that holds the avatar");
            Assert.That(_client.MovedIntoRegion, Is.EqualTo(moved), "no AgentMovementComplete from here");
            Assert.That(_rider.IsChildAgent, Is.True, "and no second root");
        }

        [Test]
        public void TheViewerThatReachesTheRegionBeyondTakesTheWalkerOverAndNothingOfTheAvatarChanges()
        {
            Scene east = TheWalkersRegions()[1];
            TheWalkerArrivesProvisionally();
            Step(_scene, 2);
            TheWalkerReachesTheEastEdge(_rider, _scene);
            WaitFor(() => _rider.PassedOn);
            ScenePresence held = east.GetScenePresence(_client.AgentId);
            uint localId = held.LocalId;
            MockClientAPI viewer = new MockClientAPI { AgentId = _client.AgentId, SessionId = _client.SessionId, Scene = east };

            east.AddNewClient(viewer, false);
            viewer.RaiseCompleteMovement();

            Assert.That(east.GetScenePresence(_client.AgentId), Is.SameAs(held), "the same presence");
            Assert.That(held.IsHeld, Is.False, "taken over");
            Assert.That(held.ControllingClient, Is.SameAs(viewer));
            Assert.That(held.LocalId, Is.EqualTo(localId));
            Assert.That(viewer.MovedIntoRegion, Is.EqualTo(1), "the only region that sends AgentMovementComplete");
            Assert.That(east.HeldSlotsInUse, Is.EqualTo(0), "the slot is given back");
        }

        [Test]
        public void AViewerThatArrivesWhileTheAvatarIsBeingPassedOnWaitsForTheOutcomeAndIsSentAfterTheAvatar()
        {
            Scene east = TheWalkersRegions()[1];
            TaskCompletionSource<HeldAvatarReply> gate = new TaskCompletionSource<HeldAvatarReply>();
            RecordTheEntriesSent(_scene, async (target, entry) =>
            {
                await gate.Task;
                return await _local.SendHeldAvatar(target, entry);
            });
            TheWalkerArrivesProvisionally();
            Step(_scene, 2);
            TheWalkerReachesTheEastEdge(_rider, _scene);
            WaitFor(() => EntriesSent == 1);
            RecordingEventQueue queue = QueueOf(_scene);

            Task arrival = Task.Run(() => _client.RaiseCompleteMovement());
            Thread.Sleep(300);
            Assert.That(arrival.IsCompleted, Is.False, "the viewer's arrival waits for the outcome");
            Assert.That(_rider.IsChildAgent, Is.True, "no root is made meanwhile");
            gate.SetResult(null);
            Assert.That(arrival.Wait(10000), Is.True);
            WaitFor(() => queue.Finished.Count > 0);

            Assert.That(_rider.PassedOn, Is.True);
            Assert.That(_rider.IsChildAgent, Is.True, "one root only: the next region's held avatar");
            Assert.That(queue.Finished, Has.Count.EqualTo(1));
            Assert.That(queue.Finished[0].Handle, Is.EqualTo(east.RegionInfo.RegionHandle));
        }

        [Test]
        public void AViewerThatArrivesWhileTheAvatarIsBeingPassedOnAndRefusedIsMadeTheRootAsToday()
        {
            TheWalkersRegions();
            TaskCompletionSource<HeldAvatarReply> gate = new TaskCompletionSource<HeldAvatarReply>();
            RecordTheEntriesSent(_scene, async (target, entry) => await gate.Task);
            TheWalkerArrivesProvisionally();
            Step(_scene, 2);
            TheWalkerReachesTheEastEdge(_rider, _scene);
            WaitFor(() => EntriesSent == 1);

            Task arrival = Task.Run(() => _client.RaiseCompleteMovement());
            Thread.Sleep(200);
            gate.SetResult(new HeldAvatarReply { Status = 200, Taken = false });
            Assert.That(arrival.Wait(10000), Is.True);

            Assert.That(_rider.IsChildAgent, Is.False, "the avatar was not passed on: the arrival is the root's, as it always was");
            Assert.That(_rider.PassedOn, Is.False);
        }

        [Test]
        public void TheWalkerIsListedAtTheUserServerByTheRegionItWentOnFromAndByTheOneThatHoldsIt()
        {
            Scene east = TheWalkersRegions()[1];
            HeldCalls atFirst = ReportsOf(_scene);
            HeldCalls atEast = ReportsOf(east);
            TheWalkerArrivesProvisionally();
            Step(_scene, 2);

            TheWalkerReachesTheEastEdge(_rider, _scene);
            WaitFor(() => _rider.PassedOn);
            WaitFor(() => atFirst.HeldCount > 0 && atEast.HeldCount > 0);

            Assert.That(atEast.Held.Single().Region, Is.EqualTo(east.RegionInfo.RegionHandle));
            Assert.That(atEast.Held.Single().Session, Is.EqualTo(_client.SessionId));
            Assert.That(atEast.Held.Single().Left, Is.GreaterThan(TimeSpan.FromSeconds(25)).And.LessThanOrEqualTo(HeldRules.Timeout));
            Assert.That(atFirst.Held.Single().Region, Is.EqualTo(_scene.RegionInfo.RegionHandle), "it holds the viewer's circuit as a child");
            Assert.That(atFirst.Held.Single().Left, Is.EqualTo(atEast.Held.Single().Left).Within(TimeSpan.FromSeconds(2)));
        }

        [Test]
        public void TheWalkerHeldInTheNextRegionEndsAtTheThirtySecondsAsAHeldRideDoes()
        {
            Scene east = TheWalkersRegions()[1];
            HeldCalls atEast = ReportsOf(east);
            TheWalkerArrivesProvisionally();
            Step(_scene, 2);
            TheWalkerReachesTheEastEdge(_rider, _scene);
            WaitFor(() => _rider.PassedOn);
            ScenePresence held = east.GetScenePresence(_client.AgentId);
            List<ulong> asked = new List<ulong>();
            east.RiderQuerySender = (handle, agent, session, hops) => { lock (asked) asked.Add(handle); return Task.FromResult((200, RiderAnswer.NotHere.ToBody())); };   // the first region: the walker is not there

            Interlocked.Add(ref _provisionalClock, (long)HeldRules.Timeout.TotalMilliseconds + 1);
            held.Update();
            WaitFor(() => east.GetScenePresence(_client.AgentId) == null);

            Assert.That(east.GetScenePresence(_client.AgentId), Is.Null, "the session ended there");
            Assert.That(east.HeldSlotsInUse, Is.EqualTo(0));
            WaitFor(() => atEast.EndedCount > 0);
            Assert.That(asked, Is.EqualTo(new[] { _sender }), "the region its viewer was last live in is asked");
            Assert.That(atEast.EndedCount, Is.EqualTo(1), "and says the avatar is not there");
        }

        // ---- a standing held avatar at a border (point 12, third bullet) --------------------------------------------------------------------

        private ScenePresence AHeldWalkerAtTheFirstRegion(Scene scene, UUID agent, uint epoch, float x, Vector3 velocity, out HeldRiderEntry entry)
        {
            entry = StandingEntry(agent, UUID.Random(), _sender, epoch, new Vector3(x, 128f, (float)scene.Heightmap[(int)x, 128] + 1.5f), velocity);
            Assert.That(scene.IncomingHeldAvatar(entry, out _), Is.True);
            ScenePresence held = scene.GetScenePresence(agent);
            Assert.That(held.IsHeld, Is.True);
            return held;
        }

        [Test]
        public void AnEntryOfAnAvatarOnFootMakesItHeldStandingWithItsVelocityAndTheCharacterOfAHeldRoot()
        {
            Scene east = TheWalkersRegions()[1];
            UUID agent = UUID.Random();

            ScenePresence held = AHeldWalkerAtTheFirstRegion(east, agent, 5, 100f, new Vector3(0f, 6f, 0f), out HeldRiderEntry entry);

            Assert.That(held.IsChildAgent, Is.False);
            Assert.That(held.ControllingClient, Is.TypeOf<HeldClient>());
            Assert.That(held.PhysicsActor, Is.Not.Null, "an avatar on foot has a character");
            Assert.That(held.GetPosInfo().Parent, Is.Null, "standing");
            Assert.That(east.HeldSlotsInUse, Is.EqualTo(1));
            Assert.That(held.CanBeDamaged, Is.False, "a held avatar cannot be hurt");
        }

        [Test]
        public void AStandingHeldAvatarThatReachesABorderCrossesOnAloneAndTheRegionItLeftKeepsAPointer()
        {
            Scene east = TheWalkersRegions()[1];
            RecordTheEntriesSent(_scene);
            ScenePresence held = AHeldWalkerAtTheFirstRegion(_scene, UUID.Random(), 5, 250f, new Vector3(5f, 0f, 0f), out HeldRiderEntry entry);
            Step(_scene, 2);

            TheWalkerReachesTheEastEdge(held, _scene);
            WaitFor(() => held.PassedOn);

            ScenePresence atEast = east.GetScenePresence(entry.AgentId);
            Assert.That(atEast?.IsHeld, Is.True);
            Assert.That(held.PassedOn, Is.True);
            Assert.That(held.IsHeld, Is.False, "this region holds a child with the viewer's circuit and a pointer");
            Assert.That(_scene.HeldSlotsInUse, Is.EqualTo(0));
            Assert.That(east.HeldSlotsInUse, Is.EqualTo(1));
            Assert.That(_scene.ForwardPointers.Find(entry.AgentId, entry.SessionId)?.NextHandle, Is.EqualTo(east.RegionInfo.RegionHandle));
            Assert.That(_entriesSent.Single().State.ControlFlags & AtPos, Is.EqualTo(0u), "nothing it was pressing goes with it");
        }

        [Test]
        public void AStandingHeldAvatarThatTheNeighbourDoesNotTakeStaysHeldAndInsideAndItsEndIsAsBefore()
        {
            Scene east = TheWalkersRegions()[1];
            RecordTheEntriesSent(_scene, (target, entry) => Task.FromResult(new HeldAvatarReply { Status = 200, Taken = false }));
            ScenePresence held = AHeldWalkerAtTheFirstRegion(_scene, UUID.Random(), 5, 250f, new Vector3(5f, 0f, 0f), out HeldRiderEntry entry);
            Step(_scene, 2);

            TheWalkerReachesTheEastEdge(held, _scene);
            WaitFor(() => EntriesSent == 1);
            Settle();

            Assert.That(held.IsHeld, Is.True);
            Assert.That(held.PassedOn, Is.False);
            Assert.That(held.IsBeingPassedOnFoot, Is.False, "the outcome was told: nothing waits for it");
            Assert.That(east.GetScenePresence(entry.AgentId), Is.Null);
            Assert.That(_scene.HeldSlotsInUse, Is.EqualTo(1));
        }

        [Test]
        public void AWalkerGoesOnThroughSeveralRegionsAndEachKeepsAPointerToTheNextAndTheQueryFollowsThemToTheHolder()
        {
            Scene[] regions = TheWalkersRegions(2);
            Scene east = regions[1];
            Scene far = regions[2];
            TheWalkerArrivesProvisionally();
            Step(_scene, 2);
            TheWalkerReachesTheEastEdge(_rider, _scene);
            WaitFor(() => _rider.PassedOn);
            ScenePresence atEast = east.GetScenePresence(_client.AgentId);
            Step(east, 2);

            TheWalkerReachesTheEastEdge(atEast, east);
            WaitFor(() => atEast.PassedOn);

            ScenePresence atFar = far.GetScenePresence(_client.AgentId);
            Assert.That(atFar?.IsHeld, Is.True, "held in the third region");
            Assert.That(east.ForwardPointers.Find(_client.AgentId, _client.SessionId)?.NextHandle, Is.EqualTo(far.RegionInfo.RegionHandle));
            Assert.That(_scene.IncomingRiderQuery(_client.AgentId, _client.SessionId, 0).Where, Is.EqualTo(RiderWhere.Passed));
            RiderAnswer answer = _scene.IncomingRiderQuery(_client.AgentId, _client.SessionId, 0);
            Assert.That(answer.Handle, Is.EqualTo(far.RegionInfo.RegionHandle), "the first region's pointer leads, through the second's, to the holder");
            Assert.That(far.HeldSlotsInUse, Is.EqualTo(1));
            Assert.That(east.HeldSlotsInUse, Is.EqualTo(0));
        }

        [Test]
        public void AViewerThatArrivesAtTheFirstRegionAfterTheWalkerWentOnTwiceIsSentToTheHolder()
        {
            Scene[] regions = TheWalkersRegions(2);
            Scene east = regions[1];
            Scene far = regions[2];
            TheWalkerArrivesProvisionally();
            Step(_scene, 2);
            TheWalkerReachesTheEastEdge(_rider, _scene);
            WaitFor(() => _rider.PassedOn);
            ScenePresence atEast = east.GetScenePresence(_client.AgentId);
            Step(east, 2);
            TheWalkerReachesTheEastEdge(atEast, east);
            WaitFor(() => atEast.PassedOn);
            RecordingEventQueue queue = QueueOf(_scene);

            _client.RaiseCompleteMovement();
            WaitFor(() => queue.Finished.Count > 0);

            Assert.That(queue.Finished.Single().Handle, Is.EqualTo(far.RegionInfo.RegionHandle));
            Assert.That(_rider.IsChildAgent, Is.True);
        }

        // ---- what a region takes of an entry (the route's own rules) -------------------------------------------------------------------------

        [Test]
        public void AnEntryThatNamesASeatAnAvatarOfAnUnregisteredSenderOrAnEntryWithNoEpochOrNoTimeIsNotTaken()
        {
            Scene east = TheWalkersRegions()[1];
            UUID agent = UUID.Random();
            UUID session = UUID.Random();
            Vector3 where = new Vector3(2f, 128f, 40f);
            HeldRiderEntry seated = StandingEntry(agent, session, _scene.RegionInfo.RegionHandle, 5, where, Vector3.Zero);
            seated.State.SatOnGroup = _vehicle.UUID;
            seated.State.SatOnPrim = _seat.UUID;
            HeldRiderEntry stranger = StandingEntry(agent, session, Util.RegionHandleFromLocation(5000, 5000), 5, where, Vector3.Zero);
            HeldRiderEntry noEpoch = StandingEntry(agent, session, _scene.RegionInfo.RegionHandle, 0, where, Vector3.Zero);
            HeldRiderEntry noTime = StandingEntry(agent, session, _scene.RegionInfo.RegionHandle, 5, where, Vector3.Zero, TimeSpan.Zero);
            HeldRiderEntry someoneElse = StandingEntry(agent, session, _scene.RegionInfo.RegionHandle, 5, where, Vector3.Zero);
            someoneElse.AgentId = UUID.Random();
            HeldRiderEntry itself = StandingEntry(agent, session, east.RegionInfo.RegionHandle, 5, where, Vector3.Zero);

            foreach (HeldRiderEntry entry in new[] { seated, stranger, noEpoch, noTime, someoneElse, itself })
                Assert.That(east.IncomingHeldAvatar(entry, out _), Is.False);

            Assert.That(east.GetScenePresence(agent), Is.Null, "no presence is left behind for a refused entry");
            Assert.That(east.HeldSlotsInUse, Is.EqualTo(0));
        }

        [Test]
        public void AnEntryForAnAvatarThatIsARootInTheRegionAlreadyIsNotTakenAndTheRootIsUntouched()
        {
            Scene east = TheWalkersRegions()[1];
            MockClientAPI other = new MockClientAPI { AgentId = UUID.Random(), SessionId = UUID.Random(), Scene = east };
            ScenePresence root = ControlsTestKit.Present(east, other, child: false);

            Assert.That(east.IncomingHeldAvatar(StandingEntry(other.AgentId, other.SessionId, _scene.RegionInfo.RegionHandle, 5, new Vector3(2f, 128f, 40f), Vector3.Zero), out _), Is.False);

            Assert.That(root.IsHeld, Is.False);
            Assert.That(east.GetScenePresence(other.AgentId), Is.SameAs(root));
        }

        [Test]
        public void AnEntryForAChildOfTheViewerTheRegionHasKeepsThatPresenceAndNamesItsPathInTheAnswer()
        {
            Scene east = TheWalkersRegions()[1];
            MockClientAPI viewerAtEast = new MockClientAPI { AgentId = _client.AgentId, SessionId = _client.SessionId, Scene = east };
            ScenePresence child = ControlsTestKit.Present(east, viewerAtEast, child: true);
            child.ProvisionalClock = () => Interlocked.Read(ref _provisionalClock);
            HeldRiderEntry entry = StandingEntry(_client.AgentId, _client.SessionId, _scene.RegionInfo.RegionHandle, 5, new Vector3(2f, 128f, 40f), new Vector3(3f, 0f, 0f));

            Assert.That(east.IncomingHeldAvatar(entry, out string capsPath), Is.True);

            Assert.That(east.GetScenePresence(_client.AgentId), Is.SameAs(child), "the viewer's own circuit there is the presence that is held");
            Assert.That(child.IsHeld, Is.True);
            Assert.That(capsPath, Is.EqualTo(CapsPathOf(child)), "the path this region registered for the viewer, which the sender's pointer then names");
        }

        [Test]
        public void ATakenAvatarOnFootTakesNoForwardedControlsAndItsTimeIsTheEntrysNotAFreshThirtySeconds()
        {
            Scene east = TheWalkersRegions()[1];
            HeldRiderEntry entry = StandingEntry(UUID.Random(), UUID.Random(), _scene.RegionInfo.RegionHandle, 5, new Vector3(2f, 128f, 40f), Vector3.Zero, TimeSpan.FromSeconds(12));

            Assert.That(east.IncomingHeldAvatar(entry, out _), Is.True);
            ScenePresence held = east.GetScenePresence(entry.AgentId);
            ControlsOutcome outcome = east.IncomingForwardedControls(entry.AgentId, new ControlsForwardMessage
            {
                SenderRegion = _scene.RegionInfo.RegionHandle, Epoch = 5, Sequence = 1, ControlFlags = AtPos,
                BodyRotation = Quaternion.Identity, HeadRotation = Quaternion.Identity, CameraAtAxis = Vector3.UnitX, CameraLeftAxis = Vector3.UnitY, CameraUpAxis = Vector3.UnitZ, Far = 64f,
            });

            Assert.That(outcome, Is.Not.EqualTo(ControlsOutcome.Delivered), "no input reaches it");
            Interlocked.Add(ref _provisionalClock, 13_000);
            held.Update();
            WaitFor(() => east.GetScenePresence(entry.AgentId) == null);
            Assert.That(east.GetScenePresence(entry.AgentId), Is.Null, "the 12 s that were left have run out, not 30");
        }

        [Test]
        public void AnEntryThatClaimsMoreThanThirtySecondsIsHeldForThirtyAtMost()
        {
            Scene east = TheWalkersRegions()[1];
            HeldRiderEntry entry = StandingEntry(UUID.Random(), UUID.Random(), _scene.RegionInfo.RegionHandle, 5, new Vector3(2f, 128f, 40f), Vector3.Zero, TimeSpan.FromMinutes(10));

            Assert.That(east.IncomingHeldAvatar(entry, out _), Is.True);
            ScenePresence held = east.GetScenePresence(entry.AgentId);
            Interlocked.Add(ref _provisionalClock, 31_000);
            held.Update();
            WaitFor(() => east.GetScenePresence(entry.AgentId) == null);
            Assert.That(east.GetScenePresence(entry.AgentId), Is.Null, "the sender's word on the time is read as at most 30 s");
        }

        // ---- the held ride's own crossing is answered whatever the pass-on did to the epoch this region sends with ------------------------------------

        [Test]
        public void ThePassOnOfAHeldRideThatWasAbandonedLeavesTheRegionLeftsQueryAnsweredRootNeverUnknown()
        {
            Accept(5);
            Assert.That(_scene.IncomingCrossingQuery(_client.AgentId, _sender, Chain, 5), Is.EqualTo(CrossingAnswer.Root));

            Assert.That(_rider.TryBeginPassOn(_vehicle, out HeldRiderEntry entry), Is.True);   // records the epoch the entry carries: one more than the one held
            Assert.That(_scene.IncomingCrossingQuery(_client.AgentId, _sender, Chain, 5), Is.EqualTo(CrossingAnswer.Root).Or.EqualTo(CrossingAnswer.Superseded), "while the entry is on its way");

            _rider.AbandonPassOn();   // the region entered did not take it
            Assert.That(_rider.IsHeld, Is.True);
            Assert.That(_scene.IncomingCrossingQuery(_client.AgentId, _sender, Chain, 5), Is.EqualTo(CrossingAnswer.Root).Or.EqualTo(CrossingAnswer.Superseded), "the avatar is held here: the crossing was taken, never unknown");

            _client.RaiseCompleteMovement();   // the viewer takes the avatar over
            Assert.That(_rider.IsHeld, Is.False);
            Assert.That(_scene.IncomingCrossingQuery(_client.AgentId, _sender, Chain, 5), Is.EqualTo(CrossingAnswer.Root).Or.EqualTo(CrossingAnswer.Superseded), "and after the takeover");
        }

        // ---- the commit signal (the rider query of the region left) --------------------------------------------------------------------------

        [Test]
        public void ARegionThatSentTheViewerToCrossAnswersTheRiderQueryHeldUntilItCommitsAndNoneAfter()
        {
            LeftRide leaving = TheRideLeaves(ride: false);
            UUID agent = leaving.Viewer.AgentId;
            UUID session = leaving.Viewer.SessionId;
            Assert.That(_scene.IncomingRiderQuery(agent, session, 0).Where, Is.EqualTo(RiderWhere.None), "a child of a viewer that is not crossing is nowhere here");

            leaving.Left.NoteCrossingUncommitted(true);   // set before the avatar is made a child
            Assert.That(_scene.IncomingRiderQuery(agent, session, 0).Where, Is.EqualTo(RiderWhere.Held), "the avatar may still be taken back here");
            Assert.That(_scene.IncomingRiderQuery(agent, UUID.Random(), 0).Where, Is.EqualTo(RiderWhere.None), "only for the viewer's own session");

            leaving.State.Commit();   // the viewer was told to cross

            Assert.That(_scene.IncomingRiderQuery(agent, session, 0).Where, Is.EqualTo(RiderWhere.None), "from the commit the region holds nothing of the session");
        }

        [Test]
        public void TheUncommittedMarkLapsesOnItsOwnSoALostRollbackNeverAnswersHeldForever()
        {
            LeftRide leaving = TheRideLeaves(ride: false);
            leaving.Left.ProvisionalClock = () => Interlocked.Read(ref _provisionalClock);
            leaving.Left.NoteCrossingUncommitted(true);
            Assert.That(leaving.Left.CrossingIsUncommitted, Is.True);

            Interlocked.Add(ref _provisionalClock, (long)HeldRules.Timeout.TotalMilliseconds + 1);

            Assert.That(leaving.Left.CrossingIsUncommitted, Is.False);
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.Framework;
using Halcyon.Framework.Communications.Messages;
using Halcyon.Region.CoreModules.ServiceConnectors.Interregion;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// The forward pointers, the rider query, the redirect of a late viewer and the forwarded controls relayed along the pointers (ADR 0048 point 4; A8 stage 3), and the 30 s end that tells the viewer why where the
    /// query confirms the rider is not there (the amendment of 2026-12-07). The regions are the three of "a vehicle carries its held riders on": the first holder (<c>_scene</c>), the second and the third, with the
    /// region the ride came from (<c>west</c>) behind them.
    /// </summary>
    public partial class HeldRideTests
    {
        private const uint FirstRegionX = 1000;

        private static SimpleRegionInfo InfoOf(Scene scene)
        {
            return new SimpleRegionInfo(scene.RegionInfo.RegionLocX, scene.RegionInfo.RegionLocY, new IPEndPoint(IPAddress.Loopback, 9100 + (int)scene.RegionInfo.RegionLocX), "127.0.0.1");
        }

        /// <summary>Every region knows every other as the grid has registered it, and the pointers' clocks are the test's.</summary>
        private void TheRegionsKnowEachOther(params Scene[] scenes)
        {
            foreach (Scene scene in scenes)
            {
                scene.ForwardPointers.Clock = () => Interlocked.Read(ref _provisionalClock);
                List<SimpleRegionInfo> others = scenes.Where(o => o != scene).Select(InfoOf).ToList();
                others.Add(new SimpleRegionInfo(999, 1000, new IPEndPoint(IPAddress.Loopback, 9001), "127.0.0.1"));
                scene.SurroundingRegions.Registered = new RegisteredRegions(() => others);
                FieldInfo field = typeof(SurroundingRegionManager).GetField("_knownNeighbors", BindingFlags.Instance | BindingFlags.NonPublic);
                Dictionary<ulong, KnownNeighborRegion> known = (Dictionary<ulong, KnownNeighborRegion>)field.GetValue(scene.SurroundingRegions);
                lock (known)
                {
                    foreach (SimpleRegionInfo other in others)
                        known[other.RegionHandle] = new KnownNeighborRegion { RegionInfo = other, LastPingReceivedOn = Util.GetLongTickCount() };
                }
            }
        }

        private static string CapsPathOf(ScenePresence presence)
        {
            object connection = typeof(ScenePresence).GetField("m_connection", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(presence);
            AgentCircuitData circuit = (AgentCircuitData)connection.GetType().GetProperty("CircuitData").GetValue(connection);
            return circuit.CapsPath;
        }

        private (Scene Second, Scene Third) TheVehicleGoesOnTwice(bool viewerHasACircuitAtSecond = false, MockClientAPI viewerAtSecond = null)
        {
            JoinTheComms();
            Scene second = AddRegion(1001);
            Scene third = AddRegion(1002);
            TheRegionsKnowEachOther(_scene, second, third);
            if (viewerHasACircuitAtSecond)
            {
                ScenePresence childAtSecond = ControlsTestKit.Present(second, viewerAtSecond, child: true);
                childAtSecond.ProvisionalClock = () => Interlocked.Read(ref _provisionalClock);
            }
            Accept(5);
            Assert.That(CrossOn(_scene, second, _vehicle), Is.True);
            Assert.That(CrossOn(second, third, VehicleIn(second)), Is.True);
            return (second, third);
        }

        private RecordingEventQueue QueueOf(Scene scene)
        {
            RecordingEventQueue queue = new RecordingEventQueue();
            scene.RegisterModuleInterface<IEventQueue>(queue);
            return queue;
        }

        // ---- the forward pointer (point 4) ---------------------------------------------------------------------------------------------------

        [Test]
        public void AHolderThatPassesTheRiderOnKeepsAPointerToWhereItWentAndWhatItTookAndSent()
        {
            JoinTheComms();
            Scene second = AddRegion(1001);
            TheRegionsKnowEachOther(_scene, second);
            Accept(5);

            CrossOn(_scene, second, _vehicle);

            ForwardPointer pointer = _scene.ForwardPointers.Find(_client.AgentId, _client.SessionId);
            Assert.That(pointer, Is.Not.Null, "the avatar went on: a pointer says where");
            Assert.That(pointer.NextHandle, Is.EqualTo(second.RegionInfo.RegionHandle));
            Assert.That(pointer.NextPath, Is.EqualTo(CapsPathOf(second.GetScenePresence(_client.AgentId))), "the capability path this region gave the region it passed the avatar to");
            Assert.That(pointer.ReceivedFrom, Is.EqualTo(_sender), "what this region took of the ride");
            Assert.That(pointer.ReceivedEpoch, Is.EqualTo(5u));
            Assert.That(pointer.Chain, Is.EqualTo(Chain));
            Assert.That(pointer.SentEpoch, Is.EqualTo(6u), "and what it sent with it");
        }

        [Test]
        public void ThePointerOutlastsWhatIsLeftOfTheThirtySecondsByTenSecondsAndThenLapses()
        {
            JoinTheComms();
            Scene second = AddRegion(1001);
            TheRegionsKnowEachOther(_scene, second);
            Accept(5);
            Interlocked.Add(ref _provisionalClock, 12_000);   // 18 s are left of the 30 s
            CrossOn(_scene, second, _vehicle);

            Interlocked.Add(ref _provisionalClock, 27_000);   // 39 s after the acceptance: 9 s past the end of the hold, inside the margin
            Assert.That(_scene.ForwardPointers.Find(_client.AgentId, _client.SessionId), Is.Not.Null, "a viewer still on its way when the time runs out is still sent on");

            Interlocked.Add(ref _provisionalClock, 2_000);   // 41 s: over the margin of 10 s
            Assert.That(_scene.ForwardPointers.Find(_client.AgentId, _client.SessionId), Is.Null);
            Assert.That(_scene.ForwardPointers.Count, Is.EqualTo(0));
        }

        [Test]
        public void AHolderThatTakesTheRiderBackHoldsItAndNoLongerKeepsAPointerForIt()
        {
            JoinTheComms();
            Scene second = AddRegion(1001);
            TheRegionsKnowEachOther(_scene, second);
            Accept(5);
            CrossOn(_scene, second, _vehicle);
            Assert.That(_scene.ForwardPointers.Find(_client.AgentId, _client.SessionId), Is.Not.Null);

            Assert.That(CrossOn(second, _scene, VehicleIn(second)), Is.True, "the vehicle comes back");

            Assert.That(_rider.IsHeld, Is.True, "held here again");
            Assert.That(_scene.ForwardPointers.Find(_client.AgentId), Is.Null, "a region holds the avatar or a pointer for it, never both");
            Assert.That(second.ForwardPointers.Find(_client.AgentId, _client.SessionId), Is.Not.Null, "and the region it left keeps one");
        }

        [Test]
        public void ThePointersOfAChainOfPassOnsRunFromRegionToRegion()
        {
            (Scene second, Scene third) = TheVehicleGoesOnTwice();

            ForwardPointer first = _scene.ForwardPointers.Find(_client.AgentId, _client.SessionId);
            ForwardPointer middle = second.ForwardPointers.Find(_client.AgentId, _client.SessionId);
            Assert.That(first.NextHandle, Is.EqualTo(second.RegionInfo.RegionHandle));
            Assert.That(middle.NextHandle, Is.EqualTo(third.RegionInfo.RegionHandle));
            Assert.That(middle.ReceivedFrom, Is.EqualTo(_scene.RegionInfo.RegionHandle));
            Assert.That(middle.ReceivedEpoch, Is.EqualTo(6u));
            Assert.That(middle.SentEpoch, Is.EqualTo(7u));
            Assert.That(third.ForwardPointers.Find(_client.AgentId), Is.Null, "the holder keeps none");
        }

        [Test]
        public void APassOnOverTheCapOfPointersLeavesTheRiderBehindStandingAndHeld()
        {
            JoinTheComms();
            Scene second = AddRegion(1001);
            TheRegionsKnowEachOther(_scene, second);
            for (int i = 0; i < HeldRules.PointersPerRegion; i++)
                _scene.ForwardPointers.Set(new ForwardPointer { AgentId = UUID.Random(), SessionId = UUID.Random(), ExpiresAt = long.MaxValue });
            Accept(5);

            Assert.That(CrossOn(_scene, second, _vehicle), Is.True, "the vehicle goes on");

            Assert.That(second.GetScenePresence(_client.AgentId), Is.Null, "the rider is not carried: nothing could say where it went");
            Assert.That(_rider.IsHeld, Is.True, "it stays, standing, as for an entry that is not taken");
            Assert.That(_scene.ForwardPointers.Count, Is.EqualTo(HeldRules.PointersPerRegion));
        }

        [Test]
        public void ACancelAtTheSecondHopLeavesNoPointerAtTheSecondRegionAndTheRiderHeldThere()
        {
            JoinTheComms();
            Scene second = AddRegion(1001);
            Scene third = AddRegion(1002);
            TheRegionsKnowEachOther(_scene, second, third);
            LosesTheAnswer wire = new LosesTheAnswer(_local);
            second.SetInterregionCommsForTest(wire);
            Accept(5);
            Assert.That(CrossOn(_scene, second, _vehicle), Is.True);
            wire.Lose = true;
            Assert.That(CrossOn(second, third, VehicleIn(second)), Is.False, "the sender did not hear the answer");

            Assert.That(second.ForwardPointers.Find(_client.AgentId), Is.Null, "the pass-on did not happen: no pointer");
            Assert.That(third.ForwardPointers.Count, Is.EqualTo(0));
            Assert.That(second.GetScenePresence(_client.AgentId).IsHeld, Is.True);
        }

        // ---- the rider query (point 4) -------------------------------------------------------------------------------------------------------

        [Test]
        public void ARegionThatHoldsTheRiderAnswersHeld()
        {
            Accept(5);

            RiderAnswer answer = _scene.IncomingRiderQuery(_client.AgentId, _client.SessionId, 0);

            Assert.That(answer.Where, Is.EqualTo(RiderWhere.Held));
        }

        [Test]
        public void ARegionWhoseRiderIsARootWithItsViewerAnswersHeldToo()
        {
            // a ride that was taken back leaves the avatar a live root of the region left: the 30 s end of the region entered must not kick it
            MockClientAPI live = new MockClientAPI { AgentId = UUID.Random(), SessionId = UUID.Random(), Scene = _scene };
            ControlsTestKit.Present(_scene, live, child: false);

            Assert.That(_scene.IncomingRiderQuery(live.AgentId, live.SessionId, 0).Where, Is.EqualTo(RiderWhere.Held));
        }

        [Test]
        public void ARegionAnswersNoneForARiderOfAnotherSessionAndForOneItKnowsNothingOf()
        {
            Accept(5);

            Assert.That(_scene.IncomingRiderQuery(_client.AgentId, UUID.Random(), 0).Where, Is.EqualTo(RiderWhere.None), "another session");
            Assert.That(_scene.IncomingRiderQuery(UUID.Random(), UUID.Random(), 0).Where, Is.EqualTo(RiderWhere.None), "nobody");
        }

        [Test]
        public void ARegionThatOnlyHasAPointerAsksTheNextRegionAndAnswersPassedWithTheHolderAndItsPath()
        {
            (Scene second, Scene third) = TheVehicleGoesOnTwice();

            RiderAnswer answer = _scene.IncomingRiderQuery(_client.AgentId, _client.SessionId, 0);

            Assert.That(answer.Where, Is.EqualTo(RiderWhere.Passed));
            Assert.That(answer.Handle, Is.EqualTo(third.RegionInfo.RegionHandle), "the region that holds it, two regions on");
            Assert.That(answer.Path, Is.EqualTo(CapsPathOf(third.GetScenePresence(_client.AgentId))), "with the path the holder registered");
            Assert.That(second.IncomingRiderQuery(_client.AgentId, _client.SessionId, 0).Handle, Is.EqualTo(third.RegionInfo.RegionHandle));
        }

        [Test]
        public void AOnePointerChainAnswersPassedWithTheNextRegionItself()
        {
            JoinTheComms();
            Scene second = AddRegion(1001);
            TheRegionsKnowEachOther(_scene, second);
            Accept(5);
            CrossOn(_scene, second, _vehicle);

            RiderAnswer answer = _scene.IncomingRiderQuery(_client.AgentId, _client.SessionId, 0);

            Assert.That(answer.Where, Is.EqualTo(RiderWhere.Passed));
            Assert.That(answer.Handle, Is.EqualTo(second.RegionInfo.RegionHandle));
            Assert.That(answer.Path, Is.EqualTo(CapsPathOf(second.GetScenePresence(_client.AgentId))));
        }

        [Test]
        public void AQueryThatCannotBeAskedOnIsAnsweredUnknownAndNeverNone()
        {
            (Scene second, Scene third) = TheVehicleGoesOnTwice();
            LosesTheAnswer wire = new LosesTheAnswer(_local) { FailTheRiderQuery = true };
            _scene.SetInterregionCommsForTest(wire);

            Assert.That(_scene.IncomingRiderQuery(_client.AgentId, _client.SessionId, 0).Where, Is.EqualTo(RiderWhere.Unknown), "the next region did not answer: not a certain answer of any kind");
        }

        [Test]
        public void AQueryThatHasPassedThroughEightRegionsAlreadyIsNotAskedOnAndAnswersUnknown()
        {
            (Scene second, Scene third) = TheVehicleGoesOnTwice();
            int asked = 0;
            _scene.RiderQuerySender = (handle, agent, session, hops) => { asked++; return Task.FromResult((200, "held")); };

            Assert.That(_scene.IncomingRiderQuery(_client.AgentId, _client.SessionId, AuthorityEpoch.MaxChainDepth).Where, Is.EqualTo(RiderWhere.Unknown), "eight deep is as far as it goes");
            Assert.That(asked, Is.EqualTo(0));

            Assert.That(_scene.IncomingRiderQuery(_client.AgentId, _client.SessionId, AuthorityEpoch.MaxChainDepth - 1).Where, Is.EqualTo(RiderWhere.Passed), "one fewer is asked on");
            Assert.That(asked, Is.EqualTo(1));
        }

        [Test]
        public void AQueryThatIsAskedOnCarriesOneMoreRegionInItsCount()
        {
            JoinTheComms();
            Scene second = AddRegion(1001);
            TheRegionsKnowEachOther(_scene, second);
            Accept(5);
            CrossOn(_scene, second, _vehicle);
            List<int> counts = new List<int>();
            _scene.RiderQuerySender = (handle, agent, session, hops) => { counts.Add(hops); return Task.FromResult((200, "held")); };

            _scene.IncomingRiderQuery(_client.AgentId, _client.SessionId, 3);

            Assert.That(counts, Is.EqualTo(new[] { 4 }));
        }

        [Test]
        public void AnExpiredPointerIsAnsweredNone()
        {
            JoinTheComms();
            Scene second = AddRegion(1001);
            TheRegionsKnowEachOther(_scene, second);
            Accept(5);
            CrossOn(_scene, second, _vehicle);
            Interlocked.Add(ref _provisionalClock, (long)(HeldRules.Timeout + HeldRules.PointerMargin).TotalMilliseconds + 1);

            Assert.That(_scene.IncomingRiderQuery(_client.AgentId, _client.SessionId, 0).Where, Is.EqualTo(RiderWhere.None));
        }

        // ---- the redirect (point 4) ----------------------------------------------------------------------------------------------------------

        [Test]
        public void AViewerThatArrivesAtTheFirstHolderAfterTheVehicleWentOnTwiceIsSentToTheHolderAndNoRootIsMadeThere()
        {
            (Scene second, Scene third) = TheVehicleGoesOnTwice();
            RecordingEventQueue queue = QueueOf(_scene);
            int moved = _client.MovedIntoRegion;

            _client.RaiseCompleteMovement();

            WaitFor(() => queue.Finished.Count > 0);
            Assert.That(queue.Finished, Has.Count.EqualTo(1));
            Assert.That(queue.Finished[0].Handle, Is.EqualTo(third.RegionInfo.RegionHandle), "to the region that holds the avatar now, in one step");
            Assert.That(queue.Finished[0].Agent, Is.EqualTo(_client.AgentId));
            Assert.That(_client.MovedIntoRegion, Is.EqualTo(moved), "this region sends no AgentMovementComplete: the viewer's own region does not change");
            Assert.That(_rider.IsChildAgent, Is.True, "and makes no second root");
        }

        [Test]
        public void AViewerThatArrivesAtTheSecondRegionWhichKeepsItsCircuitIsSentToTheHolder()
        {
            MockClientAPI viewerAtSecond = new MockClientAPI { AgentId = UUID.Random(), SessionId = UUID.Random(), Scene = null };
            JoinTheComms();
            Scene second = AddRegion(1001);
            Scene third = AddRegion(1002);
            TheRegionsKnowEachOther(_scene, second, third);
            viewerAtSecond = new MockClientAPI { AgentId = _client.AgentId, SessionId = _client.SessionId, Scene = second };
            ScenePresence childAtSecond = ControlsTestKit.Present(second, viewerAtSecond, child: true);
            childAtSecond.ProvisionalClock = () => Interlocked.Read(ref _provisionalClock);
            Accept(5);
            CrossOn(_scene, second, _vehicle);
            CrossOn(second, third, VehicleIn(second));
            RecordingEventQueue queue = QueueOf(second);

            viewerAtSecond.RaiseCompleteMovement();

            WaitFor(() => queue.Finished.Count > 0);
            Assert.That(queue.Finished, Has.Count.EqualTo(1));
            Assert.That(queue.Finished[0].Handle, Is.EqualTo(third.RegionInfo.RegionHandle));
            Assert.That(viewerAtSecond.MovedIntoRegion, Is.EqualTo(0));
        }

        [Test]
        public void TheRedirectNamesTheHoldersAddressFromTheGridsRecordAndTheCapabilityPathTheHolderRegistered()
        {
            (Scene second, Scene third) = TheVehicleGoesOnTwice();
            RecordingEventQueue queue = QueueOf(_scene);
            SimpleRegionInfo thirdsRecord = _scene.ResolveRegisteredRegion(third.RegionInfo.RegionHandle);

            _client.RaiseCompleteMovement();

            WaitFor(() => queue.Finished.Count > 0);
            Assert.That(queue.Finished[0].EndPoint, Is.EqualTo(thirdsRecord.ExternalEndPoint), "the grid's record of that handle, never an address from a message");
            Assert.That(queue.Finished[0].CapsUrl, Is.EqualTo(thirdsRecord.SeedCapabilityUrl(CapsPathOf(third.GetScenePresence(_client.AgentId)))));
        }

        [Test]
        public void WhenTheQueryGetsNoAnswerTheViewerIsSentToTheNextRegionOfThePointerWhichDoesTheSameWhenItArrives()
        {
            (Scene second, Scene third) = TheVehicleGoesOnTwice();
            _scene.SetInterregionCommsForTest(new LosesTheAnswer(_local) { FailTheRiderQuery = true });
            RecordingEventQueue queue = QueueOf(_scene);

            _client.RaiseCompleteMovement();

            WaitFor(() => queue.Finished.Count > 0);
            Assert.That(queue.Finished, Has.Count.EqualTo(1));
            Assert.That(queue.Finished[0].Handle, Is.EqualTo(second.RegionInfo.RegionHandle), "hop by hop: the next region of its own pointer");
            Assert.That(queue.Finished[0].CapsUrl, Does.Contain(_scene.ForwardPointers.Find(_client.AgentId).NextPath), "the capability path this region gave that region");
        }

        [Test]
        public void WhenTheRegionAskedSaysItHoldsNothingNothingIsSentToTheViewer()
        {
            JoinTheComms();
            Scene second = AddRegion(1001);
            TheRegionsKnowEachOther(_scene, second);
            Accept(5);
            CrossOn(_scene, second, _vehicle);
            second.GetScenePresence(_client.AgentId).EndHeldSessionWith("gone");
            WaitFor(() => second.GetScenePresence(_client.AgentId) == null);
            RecordingEventQueue queue = QueueOf(_scene);

            _client.RaiseCompleteMovement();

            Thread.Sleep(300);
            Assert.That(queue.Finished, Is.Empty, "the rider is not held anywhere: there is no region to send the viewer to");
            Assert.That(_client.MovedIntoRegion, Is.EqualTo(0));
        }

        [Test]
        public void AnArrivalAfterThePointerLapsedIsDroppedAsWhenThereWasNone()
        {
            (Scene second, Scene third) = TheVehicleGoesOnTwice();
            RecordingEventQueue queue = QueueOf(_scene);
            Interlocked.Add(ref _provisionalClock, (long)(HeldRules.Timeout + HeldRules.PointerMargin).TotalMilliseconds + 1);

            _client.RaiseCompleteMovement();

            Thread.Sleep(300);
            Assert.That(queue.Finished, Is.Empty);
            Assert.That(_client.MovedIntoRegion, Is.EqualTo(0));
        }

        [Test]
        public void AViewerThatReachesTheHolderOnACircuitItJustOpenedTakesTheHeldAvatarOverAndNoSecondPresenceIsMade()
        {
            (Scene second, Scene third) = TheVehicleGoesOnTwice();
            ScenePresence held = third.GetScenePresence(_client.AgentId);
            uint localId = held.LocalId;
            MockClientAPI viewer = new MockClientAPI { AgentId = _client.AgentId, SessionId = _client.SessionId, Scene = third };

            third.AddNewClient(viewer, false);
            viewer.RaiseCompleteMovement();

            Assert.That(third.GetScenePresence(_client.AgentId), Is.SameAs(held), "the same presence: the client is attached to it instead of making another");
            Assert.That(third.GetScenePresences().Count(p => p.UUID == _client.AgentId), Is.EqualTo(1));
            Assert.That(held.IsHeld, Is.False, "taken over");
            Assert.That(held.ControllingClient, Is.SameAs(viewer));
            Assert.That(held.LocalId, Is.EqualTo(localId), "as if nothing had happened");
            Assert.That(viewer.MovedIntoRegion, Is.EqualTo(1), "the only region that sends AgentMovementComplete");
            Assert.That(VehicleIn(third).IsSeatedAnywhere(_client.AgentId), Is.True);
        }

        [Test]
        public void AClientOfAnotherSessionIsNotAttachedToTheHeldAvatarAndNoSecondPresenceIsMade()
        {
            (Scene second, Scene third) = TheVehicleGoesOnTwice();
            ScenePresence held = third.GetScenePresence(_client.AgentId);
            MockClientAPI stranger = new MockClientAPI { AgentId = _client.AgentId, SessionId = UUID.Random(), Scene = third };

            third.AddNewClient(stranger, false);
            stranger.RaiseCompleteMovement();

            Assert.That(held.IsHeld, Is.True, "not taken over");
            Assert.That(third.GetScenePresences().Count(p => p.UUID == _client.AgentId), Is.EqualTo(1));
            Assert.That(stranger.MovedIntoRegion, Is.EqualTo(0));
            Assert.That(stranger.ClosedCount, Is.GreaterThan(0), "its circuit is closed");
        }

        [Test]
        public void AViewerArrivingAtTheFirstRegionAfterACancelAtTheSecondHopIsSentToTheSecondRegionWhichStillHoldsTheAvatar()
        {
            JoinTheComms();
            Scene second = AddRegion(1001);
            Scene third = AddRegion(1002);
            TheRegionsKnowEachOther(_scene, second, third);
            LosesTheAnswer wire = new LosesTheAnswer(_local);
            second.SetInterregionCommsForTest(wire);
            Accept(5);
            Assert.That(CrossOn(_scene, second, _vehicle), Is.True);
            wire.Lose = true;
            Assert.That(CrossOn(second, third, VehicleIn(second)), Is.False, "the answer of the second hop is lost: the vehicle and its rider stay in the second region");
            RecordingEventQueue queue = QueueOf(_scene);

            _client.RaiseCompleteMovement();

            WaitFor(() => queue.Finished.Count > 0);
            Assert.That(queue.Finished, Has.Count.EqualTo(1));
            Assert.That(queue.Finished[0].Handle, Is.EqualTo(second.RegionInfo.RegionHandle), "the avatar is held in the second region again: the pointer of the first region still says so");
            Assert.That(_client.MovedIntoRegion, Is.EqualTo(0));
        }

        // ---- the forwarded controls follow the pointers (point 4) ---------------------------------------------------------------------------

        private ControlsForwardMessage ControlsFrom(ulong sender, uint epoch, uint sequence, uint flags, uint hops = 0)
        {
            return new ControlsForwardMessage
            {
                SenderRegion = sender, Epoch = epoch, Sequence = sequence, ControlFlags = flags, Hops = hops,
                BodyRotation = Quaternion.Identity, HeadRotation = Quaternion.Identity,
                CameraAtAxis = Vector3.UnitX, CameraLeftAxis = Vector3.UnitY, CameraUpAxis = Vector3.UnitZ, Far = 64f,
            };
        }

        [Test]
        public void ControlsTheRegionLeftForwardsAreRelayedAlongThePointerToTheHolderInOrder()
        {
            JoinTheComms();
            Scene second = AddRegion(1001);
            TheRegionsKnowEachOther(_scene, second);
            Accept(5);
            CrossOn(_scene, second, _vehicle);
            _controlEvents.Clear();

            uint[] keys = { ControlForward, 0, ControlForward, 0 };
            for (uint i = 0; i < keys.Length; i++)
            {
                Assert.That(_scene.IncomingForwardedControls(_client.AgentId, ControlsFrom(_sender, 5, i + 1, keys[i])), Is.EqualTo(ControlsOutcome.Delivered), "taken here");
                WaitFor(() => _controlEvents.Count > i);
            }

            Assert.That(_controlEvents.Select(e => e.Held).ToArray(), Is.EqualTo(keys), "each reached the vehicle's script in the region that holds the rider, in the order it was sent");
            Assert.That(_controlEvents.All(e => e.Agent == _client.AgentId));
        }

        [Test]
        public void ControlsAreRelayedAlongTwoPointersToTheThirdRegion()
        {
            (Scene second, Scene third) = TheVehicleGoesOnTwice();
            _controlEvents.Clear();

            Assert.That(_scene.IncomingForwardedControls(_client.AgentId, ControlsFrom(_sender, 5, 1, ControlForward)), Is.EqualTo(ControlsOutcome.Delivered));
            WaitFor(() => _controlEvents.Count > 0);
            Assert.That(_scene.IncomingForwardedControls(_client.AgentId, ControlsFrom(_sender, 5, 2, 0)), Is.EqualTo(ControlsOutcome.Delivered));
            WaitFor(() => _controlEvents.Count > 1);

            Assert.That(_controlEvents.Select(e => e.Held).ToArray(), Is.EqualTo(new[] { ControlForward, 0u }), "the holder applies them");
        }

        [Test]
        public void ARelayCountsItsOwnSequenceAndEpochAndOneMoreRegionAndKeepsTheOrder()
        {
            (Scene second, Scene third) = TheVehicleGoesOnTwice();
            List<ControlsForwardMessage> sent = new List<ControlsForwardMessage>();
            _scene.ForwardedControlsSender = (info, agent, message) => { lock (sent) sent.Add(message); return Task.FromResult((200, "OK")); };

            uint[] keys = { 1, 0, 1, 0, 1 };
            for (uint i = 0; i < keys.Length; i++)
            {
                Assert.That(_scene.IncomingForwardedControls(_client.AgentId, ControlsFrom(_sender, 5, i + 1, keys[i])), Is.EqualTo(ControlsOutcome.Delivered));
                WaitFor(() => { lock (sent) return sent.Count > i; });
            }

            lock (sent)
            {
                Assert.That(sent.Select(m => m.ControlFlags).ToArray(), Is.EqualTo(keys));
                Assert.That(sent.Select(m => m.Sequence).ToArray(), Is.EqualTo(new uint[] { 1, 2, 3, 4, 5 }), "the relay's own numbers, in order");
                Assert.That(sent.All(m => m.SenderRegion == _scene.RegionInfo.RegionHandle), "sent as this region");
                Assert.That(sent.All(m => m.Epoch == 6u), "with the epoch of this region's pass-on");
                Assert.That(sent.All(m => m.Hops == 1u), "one region deep");
            }
        }

        [Test]
        public void ARelayThatHasPassedThroughEightRegionsAlreadyEndsInsteadOfGoingOn()
        {
            (Scene second, Scene third) = TheVehicleGoesOnTwice();
            int sent = 0;
            _scene.ForwardedControlsSender = (info, agent, message) => { Interlocked.Increment(ref sent); return Task.FromResult((200, "OK")); };

            Assert.That(_scene.IncomingForwardedControls(_client.AgentId, ControlsFrom(_sender, 5, 1, 1, hops: (uint)AuthorityEpoch.MaxChainDepth)), Is.EqualTo(ControlsOutcome.WindowClosed), "eight deep is as far as it goes: the keys stop");

            Thread.Sleep(200);
            Assert.That(sent, Is.EqualTo(0));
        }

        [Test]
        public void ARelayAtSevenRegionsStillGoesOnWithEight()
        {
            (Scene second, Scene third) = TheVehicleGoesOnTwice();
            List<ControlsForwardMessage> sent = new List<ControlsForwardMessage>();
            _scene.ForwardedControlsSender = (info, agent, message) => { lock (sent) sent.Add(message); return Task.FromResult((200, "OK")); };

            Assert.That(_scene.IncomingForwardedControls(_client.AgentId, ControlsFrom(_sender, 5, 1, 1, hops: (uint)AuthorityEpoch.MaxChainDepth - 1)), Is.EqualTo(ControlsOutcome.Delivered));

            WaitFor(() => { lock (sent) return sent.Count > 0; });
            lock (sent)
                Assert.That(sent.Select(m => m.Hops).ToArray(), Is.EqualTo(new[] { (uint)AuthorityEpoch.MaxChainDepth }));
        }

        [Test]
        public void ARegionOfThePreviousMinorOnTheWayEndsTheRelayAndTheKeysStop()
        {
            (Scene second, Scene third) = TheVehicleGoesOnTwice();
            int sent = 0;
            _scene.ForwardedControlsSender = (info, agent, message) => { Interlocked.Increment(ref sent); return Task.FromResult((400, "Invalid Request")); };   // what a region of the previous minor answers to a controls message

            Assert.That(_scene.IncomingForwardedControls(_client.AgentId, ControlsFrom(_sender, 5, 1, 1)), Is.EqualTo(ControlsOutcome.Delivered), "taken here: the sender cannot know");
            WaitFor(() => Volatile.Read(ref sent) > 0);

            ControlsOutcome next = ControlsOutcome.Delivered;
            for (uint i = 2; i < 100 && next == ControlsOutcome.Delivered; i++)
            {
                Thread.Sleep(10);
                next = _scene.IncomingForwardedControls(_client.AgentId, ControlsFrom(_sender, 5, i, i % 2));
            }
            Assert.That(next, Is.EqualTo(ControlsOutcome.WindowClosed), "the relay ended there: the keys stop as they do today");
            int before = Volatile.Read(ref sent);
            Thread.Sleep(200);
            Assert.That(Volatile.Read(ref sent), Is.EqualTo(before), "and nothing more is sent to it");
        }

        [Test]
        public void AfterTheTakeoverTheHolderAnswers409AndTheRelayAndTheRegionBeforeItEnd()
        {
            MockClientAPI viewerAtSecond = new MockClientAPI { AgentId = UUID.Random(), SessionId = UUID.Random() };
            JoinTheComms();
            Scene second = AddRegion(1001);
            TheRegionsKnowEachOther(_scene, second);
            viewerAtSecond = new MockClientAPI { AgentId = _client.AgentId, SessionId = _client.SessionId, Scene = second };
            ScenePresence childAtSecond = ControlsTestKit.Present(second, viewerAtSecond, child: true);
            childAtSecond.ProvisionalClock = () => Interlocked.Read(ref _provisionalClock);
            Accept(5);
            CrossOn(_scene, second, _vehicle);
            Assert.That(_scene.IncomingForwardedControls(_client.AgentId, ControlsFrom(_sender, 5, 1, 1)), Is.EqualTo(ControlsOutcome.Delivered));
            WaitFor(() => _controlEvents.Count > 0);

            viewerAtSecond.RaiseCompleteMovement();   // the viewer's own updates reach the holder now

            Assert.That(second.IncomingForwardedControls(_client.AgentId, ControlsFrom(_scene.RegionInfo.RegionHandle, 6, 9, 0)), Is.EqualTo(ControlsOutcome.Direct), "the holder answers 409 direct");
            ControlsOutcome last = ControlsOutcome.Delivered;
            for (uint i = 2; i < 100 && last == ControlsOutcome.Delivered; i++)
            {
                Thread.Sleep(10);
                last = _scene.IncomingForwardedControls(_client.AgentId, ControlsFrom(_sender, 5, i, i % 2));
            }
            Assert.That(last, Is.EqualTo(ControlsOutcome.Direct), "which ends the chain back to the region the viewer was attached to");
        }

        [Test]
        public void ControlsWithAnEpochOrASenderThePointerDidNotTakeAreRefused()
        {
            (Scene second, Scene third) = TheVehicleGoesOnTwice();

            Assert.That(_scene.IncomingForwardedControls(_client.AgentId, ControlsFrom(_sender, 4, 1, 1)), Is.EqualTo(ControlsOutcome.StaleEpoch), "an older epoch");
            Assert.That(_scene.IncomingForwardedControls(_client.AgentId, ControlsFrom(_sender, 9, 1, 1)), Is.EqualTo(ControlsOutcome.NotAuthority), "an epoch this region did not take");
            Assert.That(_scene.IncomingForwardedControls(_client.AgentId, ControlsFrom(third.RegionInfo.RegionHandle, 5, 1, 1)), Is.EqualTo(ControlsOutcome.NotAuthority), "not the region the ride came from");
            Assert.That(_scene.IncomingForwardedControls(UUID.Random(), ControlsFrom(_sender, 5, 1, 1)), Is.EqualTo(ControlsOutcome.NotAuthority), "another avatar");
        }

        [Test]
        public void TheForwardingWindowOfARideLastsAsLongAsTheHoldCanAndNotJustFiveSeconds()
        {
            Assert.That(ControlsForwardingRules.WindowFor(ride: false), Is.EqualTo(TimeSpan.FromSeconds(5)));
            Assert.That(ControlsForwardingRules.WindowFor(ride: true), Is.EqualTo(HeldRules.Timeout));

            long now = 1_000;
            ControlsForwardingWindow sending = new ControlsForwardingWindow(UUID.Random(), 1, 5, 0, m => Task.FromResult((200, "OK")), null, () => Interlocked.Read(ref now), HeldRules.Timeout);
            IncomingControlsWindow taking = new IncomingControlsWindow(5, now, HeldRules.Timeout);

            Interlocked.Add(ref now, 20_000);
            Assert.That(sending.IsOpen, Is.True, "20 s in: still open");
            Assert.That(taking.IsOpen(now), Is.True);

            Interlocked.Add(ref now, 11_000);
            Assert.That(sending.IsOpen, Is.False, "31 s in: the hold is over");
            Assert.That(taking.IsOpen(now), Is.False);
        }

        [Test]
        public void TheHolderOpensItsWindowForAsLongAsTheHold()
        {
            Accept(5);

            Assert.That(_rider.IncomingControlsLast, Is.EqualTo(HeldRules.Timeout), "a held ride's window is the hold's, not five seconds");
        }

        // ---- the 30 s end tells the viewer why where the query confirms the rider is not there (the amendment of 2026-12-07) ------------

        private void AskedAnswers(int status, string body)
        {
            _askedHandles.Clear();
            _scene.RiderQuerySender = (handle, agent, session, hops) => { _askedHandles.Add(handle); return Task.FromResult((status, body)); };
        }

        private readonly List<ulong> _askedHandles = new List<ulong>();

        [Test]
        public void AtThirtySecondsWhenTheRegionLeftSaysItHoldsNothingTheParkedViewerIsToldWhyAndClosed()
        {
            Accept(5);
            AskedAnswers(200, "none");

            PassTheDeadline();

            Assert.That(_askedHandles, Is.EqualTo(new[] { _sender }), "the region left is asked");
            Assert.That(_client.KickedEvenIfChildWith, Is.EqualTo(HeldRules.TimedOutMessage), "the viewer is told what happened");
            Assert.That(_client.ClosedCount, Is.EqualTo(1));
        }

        [Test]
        public void AtThirtySecondsWhenTheRegionLeftSaysItHoldsTheRiderTheParkedCircuitIsClosedSilently()
        {
            Accept(5);
            AskedAnswers(200, "held");

            PassTheDeadline();

            Assert.That(_client.KickedEvenIfChildWith, Is.Null, "the resident is live there: a kick would log it out");
            Assert.That(_client.ClosedCount, Is.EqualTo(1));
        }

        [Test]
        public void AtThirtySecondsWhenTheQueryGetsNoAnswerTheParkedCircuitIsClosedSilently()
        {
            Accept(5);
            AskedAnswers(0, null);

            PassTheDeadline();

            Assert.That(_askedHandles, Is.Not.Empty);
            Assert.That(_client.KickedEvenIfChildWith, Is.Null, "any failure to get an answer stays silent");
            Assert.That(_client.ClosedCount, Is.EqualTo(1));
        }

        [Test]
        public void AtThirtySecondsWhenTheQueryIsRefusedOrAnswersNonsenseTheParkedCircuitIsClosedSilently()
        {
            Accept(5);
            AskedAnswers(401, "Untrusted");

            PassTheDeadline();

            Assert.That(_client.KickedEvenIfChildWith, Is.Null);
            Assert.That(_client.ClosedCount, Is.EqualTo(1));
        }

        [Test]
        public void AtThirtySecondsWhenTheRegionLeftSaysTheRiderWentOnToAnotherRegionTheParkedCircuitIsClosedSilently()
        {
            Accept(5);
            AskedAnswers(200, "passed 1099511627776255744 abc");

            PassTheDeadline();

            Assert.That(_client.KickedEvenIfChildWith, Is.Null, "it may be live somewhere else: not certain");
        }

        [Test]
        public void AtThirtySecondsWhenTheRegionLeftSaysTheRiderWentOnToThisVeryRegionTheViewerIsToldWhy()
        {
            Accept(5);
            AskedAnswers(200, "passed " + _scene.RegionInfo.RegionHandle + " abc");

            PassTheDeadline();

            Assert.That(_client.KickedEvenIfChildWith, Is.EqualTo(HeldRules.TimedOutMessage), "it is here and nowhere else");
        }

        [Test]
        public void TheHeldAvatarIsStillAnswerableWhileTheEndAsksTheRegionLeft()
        {
            // the region left may be the one with a pointer to this region: it asks back, and this region still holds the avatar then
            Accept(5);
            RiderAnswer whileAsking = null;
            _scene.RiderQuerySender = (handle, agent, session, hops) =>
            {
                whileAsking = _scene.IncomingRiderQuery(_client.AgentId, _client.SessionId, 1);
                return Task.FromResult((200, "none"));
            };

            PassTheDeadline();

            Assert.That(whileAsking, Is.Not.Null);
            Assert.That(whileAsking.Where, Is.EqualTo(RiderWhere.Held));
        }

        [Test]
        public void AHeldAvatarWithNoParkedCircuitIsAskedAboutAtThirtySecondsToo()
        {
            JoinTheComms();
            Scene second = AddRegion(1001);
            TheRegionsKnowEachOther(_scene, second);
            Accept(5);
            CrossOn(_scene, second, _vehicle);
            ScenePresence riderAtSecond = second.GetScenePresence(_client.AgentId);
            int asked = 0;
            second.RiderQuerySender = (handle, agent, session, hops) => { Interlocked.Increment(ref asked); return Task.FromResult((200, "none")); };
            Interlocked.Add(ref _provisionalClock, (long)HeldRules.Timeout.TotalMilliseconds + 1);

            riderAtSecond.Update();
            WaitFor(() => second.GetScenePresence(_client.AgentId) == null);

            Assert.That(asked, Is.EqualTo(1), "there is no viewer's circuit to tell, but whether the session is ended for certain is decided the same way (A8 stage 4)");
        }
    }
}

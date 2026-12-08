using System;
using System.Linq;
using System.Threading;
using Halcyon.Framework;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    // The review of A8 stages 2 and 3 (ADR 0048): each test asserts the behaviour the ADR asks for, and failed at the first build.
    public partial class HeldRideTests
    {
        // S1: a new login (another session) at a region that keeps a pointer for the agent's old session gets no AgentMovementComplete.
        [Test]
        public void ANewSessionArrivingAtARegionWithAPointerOfTheOldSessionStillGetsAgentMovementComplete()
        {
            JoinTheComms();
            Scene second = AddRegion(1001);
            TheRegionsKnowEachOther(_scene, second);
            Accept(5);
            Assert.That(CrossOn(_scene, second, _vehicle), Is.True);
            Assert.That(_scene.ForwardPointers.Find(_client.AgentId), Is.Not.Null);

            // the old viewer's circuit here goes (it crashed); the resident logs in again, into this region
            _scene.RemoveClient(_client.AgentId);
            WaitFor(() => _scene.GetScenePresence(_client.AgentId) == null);
            MockClientAPI fresh = new MockClientAPI { AgentId = _client.AgentId, SessionId = UUID.Random(), Scene = _scene };
            ScenePresence login = ControlsTestKit.Present(_scene, fresh, child: true);
            login.ProvisionalClock = () => Interlocked.Read(ref _provisionalClock);

            login.CompleteMovement();

            TestContext.WriteLine($"child={login.IsChildAgent} moved={fresh.MovedIntoRegion}");
            Assert.That(login.IsChildAgent, Is.False, "an ordinary arrival of another session must not be swallowed by the old session's pointer");
        }

        // Control of the test above: the same arrival with no pointer gets its AgentMovementComplete in this harness.
        [Test]
        public void ANewSessionArrivingWithNoPointerGetsAgentMovementComplete()
        {
            _scene.RemoveClient(_client.AgentId);
            WaitFor(() => _scene.GetScenePresence(_client.AgentId) == null);
            MockClientAPI fresh = new MockClientAPI { AgentId = _client.AgentId, SessionId = UUID.Random(), Scene = _scene };
            ScenePresence login = ControlsTestKit.Present(_scene, fresh, child: true);
            login.ProvisionalClock = () => Interlocked.Read(ref _provisionalClock);

            login.CompleteMovement();

            TestContext.WriteLine($"child={login.IsChildAgent} moved={fresh.MovedIntoRegion}");
            Assert.That(login.IsChildAgent, Is.False);
        }

        // B1: a takeover whose WaitForPassOn ran before the pass-on began proceeds while the pass-on is under way: two presences of one session.
        [Test]
        public void ATakeoverRacingAPassOnNeverLeavesARootHereAndAHeldAvatarThere()
        {
            JoinTheComms();
            Scene entered = AddRegion(1001);
            Accept(5);
            _scene.m_strictAccessControl = true;   // the takeover's ban check runs between its wait for a pass-on and its lock
            ManualResetEventSlim inCheck = new ManualResetEventSlim(false);
            ManualResetEventSlim go = new ManualResetEventSlim(false);
            int armed = 1;
            _scene.Permissions.OnIsGod += (user, scene) =>
            {
                if (user == _client.AgentId && Interlocked.Exchange(ref armed, 0) == 1)
                {
                    inCheck.Set();
                    go.Wait(TimeSpan.FromSeconds(10));
                }
                return false;
            };

            Thread arrival = new Thread(() => _client.RaiseCompleteMovement());
            arrival.Start();
            Assert.That(inCheck.Wait(TimeSpan.FromSeconds(10)), Is.True, "the takeover passed its wait for a pass-on");

            bool crossed = CrossOn(_scene, entered, _vehicle);   // the pass-on begins and ends while the takeover is between its wait and its lock
            go.Set();
            arrival.Join(TimeSpan.FromSeconds(10));

            ScenePresence here = _scene.GetScenePresence(_client.AgentId);
            ScenePresence there = entered.GetScenePresence(_client.AgentId);
            TestContext.WriteLine($"crossed={crossed} hereRoot={here != null && !here.IsChildAgent} hereHeld={here?.IsHeld} thereRoot={there != null && !there.IsChildAgent} thereHeld={there?.IsHeld} moved={_client.MovedIntoRegion}");
            bool rootHere = here != null && !here.IsChildAgent;
            bool rootThere = there != null && !there.IsChildAgent;
            Assert.That(rootHere && rootThere, Is.False, "one session, one root");
        }

        // S2: a holder that had a child of the viewer (a neighbour of the viewer's region) is named with a capability path it never registered.
        [Test]
        public void TheRedirectToAHolderThatWasANeighbourNamesTheCapabilityPathThatHolderRegistered()
        {
            JoinTheComms();
            Scene second = AddRegion(1001);
            TheRegionsKnowEachOther(_scene, second);
            MockClientAPI viewerAtSecond = new MockClientAPI { AgentId = _client.AgentId, SessionId = _client.SessionId, Scene = second };
            ScenePresence childAtSecond = ControlsTestKit.Present(second, viewerAtSecond, child: true);
            childAtSecond.ProvisionalClock = () => Interlocked.Read(ref _provisionalClock);
            Accept(5);
            Assert.That(CrossOn(_scene, second, _vehicle), Is.True);
            Assert.That(second.GetScenePresence(_client.AgentId).IsHeld, Is.True);
            RecordingEventQueue queue = QueueOf(_scene);

            _client.RaiseCompleteMovement();

            WaitFor(() => queue.Finished.Count > 0);
            Assert.That(queue.Finished, Has.Count.EqualTo(1));
            Assert.That(queue.Finished[0].CapsUrl, Does.Contain(CapsPathOf(second.GetScenePresence(_client.AgentId))), "the path the holder has registered for this viewer");
        }

        // S3: A->B->C->B with the last answer lost: B removed its pointer when it accepted the entry back, the cancel undid that, and B now answers none for a rider held in C.
        [Test]
        public void ACancelledCrossingBackLeavesThePointerToTheRegionThatStillHoldsTheRider()
        {
            JoinTheComms();
            Scene second = AddRegion(1001);
            TheRegionsKnowEachOther(_scene, second);
            LosesTheAnswer wire = new LosesTheAnswer(_local);
            second.SetInterregionCommsForTest(wire);
            Accept(5);
            Assert.That(CrossOn(_scene, second, _vehicle), Is.True);
            wire.Lose = true;
            Assert.That(CrossOn(second, _scene, VehicleIn(second)), Is.False, "the answer of the crossing back is lost: the vehicle and rider stay in the second region");
            Assert.That(second.GetScenePresence(_client.AgentId).IsHeld, Is.True, "held in the second region");

            RiderAnswer answer = _scene.IncomingRiderQuery(_client.AgentId, _client.SessionId, 0);
            TestContext.WriteLine($"answer={answer} pointer={_scene.ForwardPointers.Find(_client.AgentId) != null} passedOn={_scene.GetScenePresence(_client.AgentId)?.PassedOn}");
            RecordingEventQueue queue = QueueOf(_scene);
            _client.RaiseCompleteMovement();
            Thread.Sleep(300);
            TestContext.WriteLine($"redirects={queue.Finished.Count} moved={_client.MovedIntoRegion}");
            Assert.That(answer.Where, Is.Not.EqualTo(RiderWhere.None), "the rider is held in the second region: none is a certain answer, and false");
        }

        // S4: B -> C -> B: the region the ride came from keeps forwarding to B (its own epoch), which now holds the avatar from C and refuses them: the keys stop.
        [Test]
        public void KeysStillReachTheVehicleWhenItComesBackToTheFirstHolder()
        {
            JoinTheComms();
            Scene second = AddRegion(1001);
            TheRegionsKnowEachOther(_scene, second);
            Accept(5);
            Assert.That(CrossOn(_scene, second, _vehicle), Is.True);
            Assert.That(CrossOn(second, _scene, VehicleIn(second)), Is.True);
            Assert.That(_rider.IsHeld, Is.True);
            _controlEvents.Clear();

            ControlsOutcome outcome = _scene.IncomingForwardedControls(_client.AgentId, ControlsFrom(_sender, 5, 1, ControlForward));
            TestContext.WriteLine($"outcome={outcome}");
            Assert.That(outcome, Is.EqualTo(ControlsOutcome.Delivered));
        }

        // B1, the undo and the end: a pass-on that begins after the cancel (or the end) has looked and before it has taken its locks is waited for, and the whole is decided again.
        [Test]
        public void ACancelThatLooksBeforeAPassOnBeginsAndLocksAfterItDoesNotUndoTheHoldTheVehicleHasLeftWith()
        {
            JoinTheComms();
            Scene entered = AddRegion(1001);
            TheRegionsKnowEachOther(_scene, entered);
            Accept(5);
            ManualResetEventSlim looked = new ManualResetEventSlim(false);
            ManualResetEventSlim go = new ManualResetEventSlim(false);
            _rider.HeldChangeHook = kind => { if (kind == "cancel") { looked.Set(); go.Wait(TimeSpan.FromSeconds(10)); } };
            bool undone = true;
            Thread cancel = new Thread(() => undone = _rider.UndoHeld(Chain, 5, _sender));
            cancel.Start();
            Assert.That(looked.Wait(TimeSpan.FromSeconds(10)), Is.True);
            // the pass-on is under way when the cancel is let go: it has to wait for the outcome
            _rider.PassOnHook = () => { go.Set(); Thread.Sleep(500); };

            Assert.That(CrossOn(_scene, entered, _vehicle), Is.True);
            cancel.Join(TimeSpan.FromSeconds(10));

            Assert.That(undone, Is.False, "the avatar went on with its vehicle: an acknowledged ride is never rolled back after the commit");
            Assert.That(entered.GetScenePresence(_client.AgentId)?.IsHeld, Is.True, "held where the vehicle went");
            Assert.That(_scene.ForwardPointers.Find(_client.AgentId, _client.SessionId), Is.Not.Null, "and the region left keeps its pointer");
        }

        [Test]
        public void AnEndThatLooksBeforeAPassOnBeginsAndLocksAfterItDoesNotEndTheSessionOfAnAvatarThatHasGoneOn()
        {
            JoinTheComms();
            Scene entered = AddRegion(1001);
            TheRegionsKnowEachOther(_scene, entered);
            Accept(5);
            ManualResetEventSlim looked = new ManualResetEventSlim(false);
            ManualResetEventSlim go = new ManualResetEventSlim(false);
            _rider.HeldChangeHook = kind => { if (kind == "end") { looked.Set(); go.Wait(TimeSpan.FromSeconds(10)); } };
            Thread end = new Thread(() => _rider.EndHeldSessionWith("a kick"));
            end.Start();
            Assert.That(looked.Wait(TimeSpan.FromSeconds(10)), Is.True);
            _rider.PassOnHook = () => { go.Set(); Thread.Sleep(500); };

            Assert.That(CrossOn(_scene, entered, _vehicle), Is.True);
            end.Join(TimeSpan.FromSeconds(10));

            Assert.That(entered.GetScenePresence(_client.AgentId)?.IsHeld, Is.True, "the avatar is held where the vehicle went: its session is that region's now");
            Assert.That(_scene.GetScenePresence(_client.AgentId)?.IsChildAgent, Is.True, "the region left keeps its child (the viewer's circuit), the session was not ended there");
        }

        // The sitters of a crossing are sorted once: a held sitter whose viewer took it over meanwhile is a rider with a viewer, counted and sent as one.
        [Test]
        public void ASitterWhoseViewerTookItOverWhileTheCrossingWasPreparedCrossesAsARiderWithAViewerAndIsNotLeftSeatedOnTheDepartedVehicle()
        {
            JoinTheComms();
            Scene entered = AddRegion(1001);
            TheRegionsKnowEachOther(_scene, entered);
            Accept(5);
            _scene.HeldSittersCollectedHook = () => _client.RaiseCompleteMovement();   // the viewer arrives after the sitters were sorted
            Assert.That(_rider.IsHeld, Is.True);

            bool crossed = CrossOn(_scene, entered, _vehicle);

            TestContext.WriteLine($"crossed={crossed} riderHeld={_rider.IsHeld} riderChild={_rider.IsChildAgent} expected={VehicleIn(entered)?.AvatarsToExpect} there={entered.GetScenePresence(_client.AgentId)?.IsHeld}");
            Assert.That(crossed, Is.True);
            Assert.That(entered.GetScenePresence(_client.AgentId)?.IsHeld ?? false, Is.False, "it is not carried as a held rider: its viewer has the avatar");
            Assert.That(VehicleIn(entered).AvatarsToExpect, Is.EqualTo(1), "it is a rider with a viewer: the object's message counted it");
        }

        // ADR 0048 point 4: a redirect to the region the viewer is attached to (the vehicle came back to it) names the path that region registered.
        [Test]
        public void AViewerSentBackToTheRegionItIsAttachedToIsSentWithThePathThatRegionRegistered()
        {
            JoinTheComms();
            Scene second = AddRegion(1001);
            TheRegionsKnowEachOther(_scene, second);
            MockClientAPI viewerAtSecond = new MockClientAPI { AgentId = _client.AgentId, SessionId = _client.SessionId, Scene = second };
            ScenePresence childAtSecond = ControlsTestKit.Present(second, viewerAtSecond, child: true);
            childAtSecond.ProvisionalClock = () => Interlocked.Read(ref _provisionalClock);
            Accept(5);
            Assert.That(CrossOn(_scene, second, _vehicle), Is.True);
            Assert.That(CrossOn(second, _scene, VehicleIn(second)), Is.True, "the vehicle comes back to the region the viewer is attached to");
            Assert.That(_rider.IsHeld, Is.True);
            Assert.That(second.ForwardPointers.Find(_client.AgentId, _client.SessionId)?.NextHandle, Is.EqualTo(_scene.RegionInfo.RegionHandle));
            RecordingEventQueue queue = QueueOf(second);

            viewerAtSecond.RaiseCompleteMovement();   // the viewer's CompleteAgentMovement at the second region, whose avatar has gone back

            WaitFor(() => queue.Finished.Count > 0);
            Assert.That(queue.Finished, Has.Count.EqualTo(1));
            Assert.That(queue.Finished[0].CapsUrl, Does.Contain(CapsPathOf(_rider)), "the path the region the viewer is attached to registered, which it kept when the avatar came back");
        }
    }
}

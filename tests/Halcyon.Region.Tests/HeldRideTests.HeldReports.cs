using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.Framework;
using Halcyon.Framework.Communications;
using Halcyon.Region.Framework.AvatarTransit;
using Halcyon.Region.Framework.AvatarTransit.SendStates;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// What a region tells the user server about the avatars it holds (ADR 0048 points 5 and 6; A8 stage 4): <c>agent_held</c> at the acceptance, <c>agent_session_ended</c> where the session ends for certain, a drop by
    /// <c>logoff_user</c> that reaches a child, a parked circuit and a pointer as well, and the messages a held session ended with going to the offline store. The user server is a recording fake.
    /// </summary>
    public partial class HeldRideTests
    {
        private sealed class HeldCalls
        {
            public readonly List<(UUID Agent, UUID Session, ulong Region, TimeSpan Left)> Held = new List<(UUID, UUID, ulong, TimeSpan)>();
            public readonly List<(UUID Agent, UUID Session, ulong Region, string Message)> Ended = new List<(UUID, UUID, ulong, string)>();
            public HeldListing Answer = HeldListing.Listed;
            public bool EndedAnswer = true;
            public Action<string> OnEnded;
            public ManualResetEventSlim Gate;

            public int HeldCount { get { lock (Held) return Held.Count; } }
            public int EndedCount { get { lock (Ended) return Ended.Count; } }
        }

        private static HeldCalls ReportsOf(Scene scene)
        {
            HeldCalls calls = new HeldCalls();
            scene.HeldReports = new HeldSessionReports(
                (agent, session, region, left) =>
                {
                    calls.Gate?.Wait(5000);
                    lock (calls.Held)
                        calls.Held.Add((agent, session, region, left));
                    return calls.Answer;
                },
                (agent, session, region, message) =>
                {
                    lock (calls.Ended)
                        calls.Ended.Add((agent, session, region, message));
                    calls.OnEnded?.Invoke(message);
                    return calls.EndedAnswer;
                });
            return calls;
        }

        private static void Settle()
        {
            Thread.Sleep(150);   // what must not happen has no event to wait for
        }

        // ---- agent_held (point 5) ------------------------------------------------------------------------------------------------------------

        [Test]
        public void TheAcceptanceOfAnAcknowledgedRideTellsTheUserServerTheAvatarIsHeldHere()
        {
            HeldCalls calls = ReportsOf(_scene);

            Accept(5);
            WaitFor(() => calls.HeldCount > 0);

            Assert.That(calls.HeldCount, Is.EqualTo(1));
            Assert.That(calls.Held[0].Agent, Is.EqualTo(_client.AgentId));
            Assert.That(calls.Held[0].Session, Is.EqualTo(_client.SessionId));
            Assert.That(calls.Held[0].Region, Is.EqualTo(_scene.RegionInfo.RegionHandle));
            Assert.That(calls.Held[0].Left, Is.EqualTo(HeldRules.Timeout), "a first acceptance has the whole of the 30 s");
        }

        [Test]
        public void TheReportIsMadeOffTheCrossingsPathSoASlowUserServerHoldsNothingUp()
        {
            HeldCalls calls = ReportsOf(_scene);
            calls.Gate = new ManualResetEventSlim(false);
            try
            {
                Accept(5);

                Assert.That(_rider.IsHeld, Is.True, "the hold was made while the user server had not answered");
                Assert.That(calls.HeldCount, Is.EqualTo(0));
            }
            finally
            {
                calls.Gate.Set();
            }
            WaitFor(() => calls.HeldCount > 0);
            Assert.That(calls.HeldCount, Is.EqualTo(1));
        }

        [Test]
        public void ARideThatIsNotHeldIsNotReported()
        {
            HeldCalls calls = ReportsOf(_scene);

            _scene.IncomingChildAgentDataUpdate2(Ride(_client.AgentId, 5, UUID.Random()));   // a seat that is not here
            Settle();

            Assert.That(_rider.IsHeld, Is.False);
            Assert.That(calls.HeldCount, Is.EqualTo(0));
        }

        [Test]
        public void ARetryWithAHigherEpochOfTheSameHoldIsNotReportedAgain()
        {
            HeldCalls calls = ReportsOf(_scene);
            Accept(5);
            WaitFor(() => calls.HeldCount > 0);

            Accept(6);
            Settle();

            Assert.That(calls.HeldCount, Is.EqualTo(1));
        }

        [Test]
        public void TheRegionThatTheRideIsPassedOnToReportsWhatIsLeftOfTheThirtySeconds()
        {
            JoinTheComms();
            Scene second = AddRegion(1001);
            TheRegionsKnowEachOther(_scene, second);
            HeldCalls first = ReportsOf(_scene);
            HeldCalls atSecond = ReportsOf(second);
            Accept(5);
            WaitFor(() => first.HeldCount > 0);
            Interlocked.Add(ref _provisionalClock, 12_000);   // 18 s are left

            Assert.That(CrossOn(_scene, second, _vehicle), Is.True);
            WaitFor(() => atSecond.HeldCount > 0);

            Assert.That(atSecond.HeldCount, Is.EqualTo(1), "each holder at the acceptance of a held rider entry");
            Assert.That(atSecond.Held[0].Region, Is.EqualTo(second.RegionInfo.RegionHandle));
            Assert.That(atSecond.Held[0].Session, Is.EqualTo(_client.SessionId));
            Assert.That(atSecond.Held[0].Left.TotalSeconds, Is.EqualTo(18).Within(2), "the time left, not a new 30 s");
            Assert.That(first.HeldCount, Is.EqualTo(1), "the region that passed it on stays listed, and does not report again");
        }

        [Test]
        public void StaleFromTheUserServerDropsWhatTheRegionHoldsAtOnceAndTellsTheParkedViewerWhy()
        {
            HeldCalls calls = ReportsOf(_scene);
            calls.Answer = HeldListing.Stale;

            Accept(5);
            WaitFor(() => _scene.GetScenePresence(_client.AgentId) == null);
            WaitFor(() => _client.ClosedCount > 0);

            Assert.That(_scene.GetScenePresence(_client.AgentId), Is.Null, "a new login came first: the avatar is not kept");
            Assert.That(_client.KickedEvenIfChildWith, Is.Not.Null.And.Not.Empty, "the parked circuit is told, as at a log-off");
            Assert.That(_client.ClosedCount, Is.EqualTo(1));
            Settle();
            Assert.That(calls.EndedCount, Is.EqualTo(0), "the user server said it is not this session: there is no session of this one to end there");
        }

        // A new login's viewer can reach a holder before the user server's drop and have its circuit refused: the region that is told a verified arrival of another session of an agent it holds asks the user server again.
        private AgentCircuitData ArrivalOf(UUID session)
        {
            return new AgentCircuitData { AgentID = _client.AgentId, SessionID = session, SecureSessionID = UUID.Random(), child = false, FirstName = "T", LastName = "R" };
        }

        [Test]
        public void AVerifiedArrivalOfAnotherSessionOfTheHeldAgentMakesTheHolderAskAgainAndAStaleAnswerEndsTheHold()
        {
            HeldCalls calls = ReportsOf(_scene);
            _scene.ArrivalSessions = new ArrivalSessionCheck((agent, session) => true);
            Accept(5);
            WaitFor(() => calls.HeldCount > 0);
            calls.Answer = HeldListing.Stale;   // the login has made a new session since

            Assert.That(_scene.AuthenticateUser(ArrivalOf(UUID.Random()), out _), Is.True);
            WaitFor(() => _scene.GetScenePresence(_client.AgentId) == null);

            Assert.That(_scene.GetScenePresence(_client.AgentId), Is.Null, "the old session's avatar is gone before the new viewer's circuit comes");
            Assert.That(calls.Held[calls.Held.Count - 1].Session, Is.EqualTo(_client.SessionId), "it asked about the held session, not the arriving one");
            Settle();
            Assert.That(calls.EndedCount, Is.EqualTo(0), "the user server said so: no session of this one to end");
        }

        [Test]
        public void AnArrivalOfAnotherSessionWhenTheUserServerStillListsTheHeldOneLeavesItHeld()
        {
            HeldCalls calls = ReportsOf(_scene);
            _scene.ArrivalSessions = new ArrivalSessionCheck((agent, session) => true);
            Accept(5);
            WaitFor(() => calls.HeldCount > 0);

            Assert.That(_scene.AuthenticateUser(ArrivalOf(UUID.Random()), out _), Is.True);
            WaitFor(() => calls.HeldCount > 1);
            Settle();

            Assert.That(calls.HeldCount, Is.EqualTo(2), "it asked the user server, which is the one that says");
            Assert.That(_rider.IsHeld, Is.True, "an arrival's word is not the user server's: a listed answer changes nothing");
        }

        [Test]
        public void AnArrivalOfAnotherSessionWhenTheUserServerDoesNotAnswerLeavesTheAvatarHeld()
        {
            HeldCalls calls = ReportsOf(_scene);
            _scene.ArrivalSessions = new ArrivalSessionCheck((agent, session) => true);
            Accept(5);
            WaitFor(() => calls.HeldCount > 0);
            calls.Answer = HeldListing.NoAnswer;

            _scene.AuthenticateUser(ArrivalOf(UUID.Random()), out _);
            Settle();

            Assert.That(_rider.IsHeld, Is.True);
        }

        [Test]
        public void AnArrivalOfTheHeldSessionItselfAsksNothing()
        {
            HeldCalls calls = ReportsOf(_scene);
            _scene.ArrivalSessions = new ArrivalSessionCheck((agent, session) => true);
            Accept(5);
            WaitFor(() => calls.HeldCount > 0);
            calls.Answer = HeldListing.Stale;

            Assert.That(_scene.AuthenticateUser(ArrivalOf(_client.SessionId), out _), Is.True, "a child agent of the held session");
            Settle();

            Assert.That(calls.HeldCount, Is.EqualTo(1));
            Assert.That(_rider.IsHeld, Is.True);
        }

        [Test]
        public void AnArrivalTheUserServerDoesNotConfirmAsksNothing()
        {
            HeldCalls calls = ReportsOf(_scene);
            _scene.ArrivalSessions = new ArrivalSessionCheck((agent, session) => false);
            Accept(5);
            WaitFor(() => calls.HeldCount > 0);
            calls.Answer = HeldListing.Stale;

            Assert.That(_scene.AuthenticateUser(ArrivalOf(UUID.Random()), out _), Is.False);
            Settle();

            Assert.That(calls.HeldCount, Is.EqualTo(1), "an invented session cannot make a region end a live hold or even ask");
            Assert.That(_rider.IsHeld, Is.True);
        }

        [Test]
        public void NoAnswerFromTheUserServerLeavesTheAvatarHeldAndItsTimeRunning()
        {
            HeldCalls calls = ReportsOf(_scene);
            calls.Answer = HeldListing.NoAnswer;

            Accept(5);
            WaitFor(() => calls.HeldCount > 0);
            Settle();

            Assert.That(_rider.IsHeld, Is.True);
            Assert.That(_client.KickedEvenIfChildWith, Is.Null);
            AskedAnswers(200, "none");
            PassTheDeadline();
            Assert.That(_scene.GetScenePresence(_client.AgentId), Is.Null, "at the 30 s the avatar is removed as it is for a user server that answers");
        }

        [Test]
        public void AUserServerThatThrowsInsteadOfAnsweringIsNoAnswerAndNothingEscapes()
        {
            _scene.HeldReports = new HeldSessionReports((a, s, r, t) => throw new InvalidOperationException("the user server fell over"), (a, s, r, m) => throw new InvalidOperationException("again"));

            Accept(5);
            Settle();

            Assert.That(_rider.IsHeld, Is.True);
            AskedAnswers(200, "none");
            Assert.That(() => PassTheDeadline(), Throws.Nothing);
            Assert.That(_scene.GetScenePresence(_client.AgentId), Is.Null);
        }

        // ---- agent_session_ended (point 6) ---------------------------------------------------------------------------------------------------

        [Test]
        public void AtThirtySecondsWhenTheRegionLeftSaysTheRiderIsNotThereTheUserServerIsToldTheSessionEnded()
        {
            HeldCalls calls = ReportsOf(_scene);
            Accept(5);
            AskedAnswers(200, "none");

            PassTheDeadline();
            WaitFor(() => calls.EndedCount > 0);

            Assert.That(calls.EndedCount, Is.EqualTo(1));
            Assert.That(calls.Ended[0].Agent, Is.EqualTo(_client.AgentId));
            Assert.That(calls.Ended[0].Session, Is.EqualTo(_client.SessionId));
            Assert.That(calls.Ended[0].Region, Is.EqualTo(_scene.RegionInfo.RegionHandle));
            Assert.That(calls.Ended[0].Message, Is.EqualTo(HeldRules.TimedOutMessage), "the user server sends it on to the circuits it closes");
        }

        [Test]
        public void AtThirtySecondsWhenTheRegionLeftSaysTheRiderWentOnToThisVeryRegionTheUserServerIsToldToo()
        {
            HeldCalls calls = ReportsOf(_scene);
            Accept(5);
            AskedAnswers(200, "passed " + _scene.RegionInfo.RegionHandle + " abc");

            PassTheDeadline();
            WaitFor(() => calls.EndedCount > 0);

            Assert.That(calls.EndedCount, Is.EqualTo(1));
        }

        [TestCase(200, "held")]
        [TestCase(200, "passed 1099511627776255744 abc")]
        [TestCase(0, null)]
        [TestCase(401, "Untrusted")]
        [TestCase(404, "")]
        public void AtThirtySecondsWhenTheRiderMayBeLiveSomewhereTheUserServerIsNotToldAndTheEntriesLapse(int status, string body)
        {
            // ending the session at the user server logs out the circuit of the region left: a resident who is live there must not be (ADR 0048, amendment of 2026-12-07)
            HeldCalls calls = ReportsOf(_scene);
            Accept(5);
            AskedAnswers(status, body);

            PassTheDeadline();
            Settle();

            Assert.That(calls.EndedCount, Is.EqualTo(0));
            Assert.That(_scene.GetScenePresence(_client.AgentId), Is.Null, "the region still ends what it holds");
        }

        [Test]
        public void AtThirtySecondsAHolderWithNoParkedCircuitAsksTheRegionLeftToo()
        {
            JoinTheComms();
            Scene second = AddRegion(1001);
            TheRegionsKnowEachOther(_scene, second);
            HeldCalls atSecond = ReportsOf(second);
            Accept(5);
            CrossOn(_scene, second, _vehicle);
            ScenePresence riderAtSecond = second.GetScenePresence(_client.AgentId);
            List<ulong> asked = new List<ulong>();
            second.RiderQuerySender = (handle, agent, session, hops) => { lock (asked) asked.Add(handle); return Task.FromResult((200, "none")); };
            Interlocked.Add(ref _provisionalClock, (long)HeldRules.Timeout.TotalMilliseconds + 1);

            riderAtSecond.Update();
            WaitFor(() => second.GetScenePresence(_client.AgentId) == null);
            WaitFor(() => atSecond.EndedCount > 0);

            Assert.That(asked, Is.Not.Empty, "a holder with no circuit of the viewer cannot tell whether the rider is live in the region left either");
            Assert.That(atSecond.EndedCount, Is.EqualTo(1));
        }

        [Test]
        public void AKickOfAHeldAvatarTellsTheUserServerTheSessionEndedWithTheReason()
        {
            HeldCalls calls = ReportsOf(_scene);
            Accept(5);

            _rider.ControllingClient.Kick("The grid manager kicked you out.");
            WaitFor(() => calls.EndedCount > 0);

            Assert.That(calls.EndedCount, Is.EqualTo(1));
            Assert.That(calls.Ended[0].Message, Is.EqualTo("The grid manager kicked you out."));
            Assert.That(calls.Ended[0].Session, Is.EqualTo(_client.SessionId));
        }

        [Test]
        public void AnEstateKickOfAHeldAvatarTellsTheUserServerTheSessionEnded()
        {
            HeldCalls calls = ReportsOf(_scene);
            Accept(5);

            Assert.That(_scene.EstateKick(_client.AgentId, "The estate manager has kicked you"), Is.True);
            WaitFor(() => calls.EndedCount > 0);

            Assert.That(calls.EndedCount, Is.EqualTo(1));
            Assert.That(calls.Ended[0].Message, Is.EqualTo("The estate manager has kicked you"));
        }

        [Test]
        public void ALogOffFromTheGridEndsTheHeldSessionWithoutCallingTheUserServerBack()
        {
            HeldCalls calls = ReportsOf(_scene);
            UUID secure = UUID.Random();
            _client.SecureSessionId = secure;
            Accept(5);

            _scene.HandleLogOffUserFromGrid(_client.AgentId, secure, "You logged in elsewhere");
            Settle();

            Assert.That(_scene.GetScenePresence(_client.AgentId), Is.Null);
            Assert.That(calls.EndedCount, Is.EqualTo(0), "the user server sent the drop: it knows");
        }

        [Test]
        public void ALogoutOnTheParkedCircuitEndsTheHeldSessionAndTellsTheUserServer()
        {
            HeldCalls calls = ReportsOf(_scene);
            Accept(5);

            _client.RaiseLogout();
            WaitFor(() => calls.EndedCount > 0);
            WaitFor(() => _scene.GetScenePresence(_client.AgentId) == null);

            Assert.That(calls.EndedCount, Is.EqualTo(1), "a deliberate logout while held ends the session as at the 30 s");
            Assert.That(calls.Ended[0].Message, Is.Empty, "the resident asked to leave: there is nothing to tell the circuits");
            Assert.That(_scene.GetScenePresence(_client.AgentId), Is.Null);
        }

        [Test]
        public void ATakeoverAfterTheReportLeavesTheEntryAloneAndTellsTheUserServerNothing()
        {
            HeldCalls calls = ReportsOf(_scene);
            Accept(5);
            WaitFor(() => calls.HeldCount > 0);

            _client.RaiseCompleteMovement();
            Settle();

            Assert.That(calls.HeldCount, Is.EqualTo(1));
            Assert.That(calls.EndedCount, Is.EqualTo(0), "entries lapse; a takeover does not remove them (point 5)");
        }

        // ---- the drop by logoff_user reaches everything a region holds (point 6) ---------------------------------------------------------------

        [Test]
        public void ALogOffFromTheGridClosesAChildPresenceWithTheMessageAndAWrongSessionDoesNot()
        {
            UUID secure = UUID.Random();
            MockClientAPI viewer = new MockClientAPI { AgentId = UUID.Random(), SessionId = UUID.Random(), SecureSessionId = secure, Scene = _scene };
            ScenePresence child = ControlsTestKit.Present(_scene, viewer, child: true);

            _scene.HandleLogOffUserFromGrid(viewer.AgentId, UUID.Random(), "not this one");
            Assert.That(viewer.KickedEvenIfChildWith, Is.Null);
            Assert.That(viewer.ClosedCount, Is.EqualTo(0));

            _scene.HandleLogOffUserFromGrid(viewer.AgentId, secure, "You logged in elsewhere");

            Assert.That(viewer.KickedEvenIfChildWith, Is.EqualTo("You logged in elsewhere"), "a child presence is a circuit with a viewer behind it: it is told why");
            Assert.That(viewer.ClosedCount, Is.EqualTo(1));
        }

        [Test]
        public void ALogOffFromTheGridDropsThePointerARegionKeptForTheSessionAndAWrongOneDoesNot()
        {
            JoinTheComms();
            Scene second = AddRegion(1001);
            TheRegionsKnowEachOther(_scene, second);
            UUID secure = UUID.Random();
            _client.SecureSessionId = secure;
            Accept(5);
            CrossOn(_scene, second, _vehicle);
            Assert.That(_scene.ForwardPointers.Find(_client.AgentId, _client.SessionId), Is.Not.Null, "the avatar went on: a pointer says where");

            _scene.HandleLogOffUserFromGrid(_client.AgentId, UUID.Random(), "not this one");
            Assert.That(_scene.ForwardPointers.Find(_client.AgentId, _client.SessionId), Is.Not.Null, "a wrong session drops nothing");

            _scene.HandleLogOffUserFromGrid(_client.AgentId, secure, "You logged in elsewhere");

            Assert.That(_scene.ForwardPointers.Find(_client.AgentId, _client.SessionId), Is.Null, "a viewer that comes late is not sent on to a session that is over");
        }

        // ---- the region left (point 5: "the region left, at the commit of an acknowledged ride") -------------------------------------------------

        private sealed class LeftRide
        {
            public SendAvatarState State;
            public MockClientAPI Viewer;
            public ScenePresence Left;
        }

        private LeftRide TheRideLeaves(bool ride = true, bool taken = true, TransitType type = TransitType.OutboundCrossing)
        {
            MockClientAPI viewer = new MockClientAPI { AgentId = UUID.Random(), SessionId = UUID.Random(), Scene = _scene };
            ScenePresence left = ControlsTestKit.Present(_scene, viewer, child: true);
            left.RegisterToEvents();   // a presence made for a test has not hooked the viewer's events
            TransitArguments args = new TransitArguments
            {
                UserId = viewer.AgentId, Type = type,
                DestinationRegion = new SimpleRegionInfo(1001, 1000, new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 9101), "127.0.0.1"),
                RideOnGroup = ride ? _vehicle : null,
                RideOnPart = ride ? _seat : null,
            };
            InTransitAvatar avatar = new InTransitAvatar(null, args, null) { ScenePresence = left };
            SendAvatarState state = new SendAvatarState(avatar, null);
            state.Answered(7, Chain, taken);
            return new LeftRide { State = state, Viewer = viewer, Left = left };
        }

        [Test]
        public void TheRegionLeftOfAnAcknowledgedRideReportsItAtTheCommitWithTheWholeOfTheThirtySeconds()
        {
            HeldCalls calls = ReportsOf(_scene);
            LeftRide leaving = TheRideLeaves();

            leaving.State.Commit();
            WaitFor(() => calls.HeldCount > 0);

            Assert.That(calls.HeldCount, Is.EqualTo(1));
            Assert.That(calls.Held[0].Agent, Is.EqualTo(leaving.Viewer.AgentId));
            Assert.That(calls.Held[0].Session, Is.EqualTo(leaving.Viewer.SessionId));
            Assert.That(calls.Held[0].Region, Is.EqualTo(_scene.RegionInfo.RegionHandle), "this region now holds the viewer's circuit as a child: it is listed");
            Assert.That(calls.Held[0].Left, Is.EqualTo(HeldRules.Timeout));
        }

        [Test]
        public void ACrossingThatIsNotAnAcknowledgedRideIsNotReportedAtTheCommit()
        {
            HeldCalls calls = ReportsOf(_scene);

            TheRideLeaves(ride: false).State.Commit();            // on foot
            TheRideLeaves(taken: false).State.Commit();           // the region entered did not say it took it
            TheRideLeaves(type: TransitType.OutboundTeleport).State.Commit();
            Settle();

            Assert.That(calls.HeldCount, Is.EqualTo(0), "a crossing on foot costs nothing new");
        }

        [Test]
        public void ARideThatRollsBackBeforeTheCommitIsNotReported()
        {
            HeldCalls calls = ReportsOf(_scene);
            LeftRide leaving = TheRideLeaves();
            leaving.State.ArmRollback(new Vector3(128f, 128f, 30f));
            _scene.CrossingMessageSender = (kind, target, agent, sender, chain, epoch) => Task.FromResult((200, "removed"));

            leaving.State.Rollback();
            Settle();

            Assert.That(calls.HeldCount, Is.EqualTo(0));
        }

        [Test]
        public void ADeliberateLogoutOfTheViewerAttachedToTheRegionLeftEndsTheSessionAtTheUserServer()
        {
            HeldCalls calls = ReportsOf(_scene);
            LeftRide leaving = TheRideLeaves();
            leaving.State.Commit();
            WaitFor(() => calls.HeldCount > 0);

            leaving.Viewer.RaiseLogout();
            WaitFor(() => calls.EndedCount > 0);

            Assert.That(calls.EndedCount, Is.EqualTo(1), "the user server's location moved with the held avatar: the logout would find no root here");
            Assert.That(calls.Ended[0].Session, Is.EqualTo(leaving.Viewer.SessionId));
            Assert.That(calls.Ended[0].Region, Is.EqualTo(_scene.RegionInfo.RegionHandle));
        }

        [Test]
        public void ALogoutOfAChildThatWasNeverAnAcknowledgedRidesRegionLeftReportsNothing()
        {
            HeldCalls calls = ReportsOf(_scene);
            LeftRide leaving = TheRideLeaves(ride: false);
            leaving.State.Commit();

            leaving.Viewer.RaiseLogout();
            Settle();

            Assert.That(calls.EndedCount, Is.EqualTo(0));
        }

        // ---- the messages a held session ended with (point 2) -----------------------------------------------------------------------------------

        [Test]
        public void TheMessagesTheStandInKeptAreHandedToTheOfflineStoreWhenTheSessionEnds()
        {
            ReportsOf(_scene);
            List<GridInstantMessage> stored = new List<GridInstantMessage>();
            _scene.EventManager.OnHeldAvatarMessageToStore += stored.Add;
            Accept(5);
            IClientAPI standIn = _rider.ControllingClient;
            standIn.SendInstantMessage(Message(_client.AgentId, InstantMessageDialog.MessageFromAgent, "one"));
            standIn.SendInstantMessage(Message(_client.AgentId, InstantMessageDialog.InventoryOffered, "two"));

            _rider.ControllingClient.Kick("The estate manager has kicked you");
            WaitFor(() => stored.Count >= 2);

            Assert.That(stored.ConvertAll(m => m.message), Is.EqualTo(new[] { "one", "two" }), "in order");
        }

        [Test]
        public void TheOldestMessageOfAFullQueueGoesToTheOfflineStoreAtOnce()
        {
            List<GridInstantMessage> stored = new List<GridInstantMessage>();
            _scene.EventManager.OnHeldAvatarMessageToStore += stored.Add;
            Accept(5);
            IClientAPI standIn = _rider.ControllingClient;

            for (int i = 0; i <= HeldClient.MaxQueuedMessages; i++)
                standIn.SendInstantMessage(Message(_client.AgentId, InstantMessageDialog.MessageFromAgent, "m" + i));

            Assert.That(stored.ConvertAll(m => m.message), Is.EqualTo(new[] { "m0" }));
        }

        [Test]
        public void TheMessagesAreStoredWhenTheSessionEndsAtThirtySecondsToo()
        {
            List<GridInstantMessage> stored = new List<GridInstantMessage>();
            _scene.EventManager.OnHeldAvatarMessageToStore += im => { lock (stored) stored.Add(im); };
            Accept(5);
            _rider.ControllingClient.SendInstantMessage(Message(_client.AgentId, InstantMessageDialog.MessageFromAgent, "kept"));

            PassTheDeadline();
            WaitFor(() => stored.Count > 0);

            Assert.That(stored.ConvertAll(m => m.message), Is.EqualTo(new[] { "kept" }));
        }

        [Test]
        public void MessagesTheViewerTookAtTheTakeoverAreNotStored()
        {
            List<GridInstantMessage> stored = new List<GridInstantMessage>();
            _scene.EventManager.OnHeldAvatarMessageToStore += stored.Add;
            Accept(5);
            _rider.ControllingClient.SendInstantMessage(Message(_client.AgentId, InstantMessageDialog.MessageFromAgent, "kept"));

            _client.RaiseCompleteMovement();
            Settle();

            Assert.That(stored, Is.Empty);
            Assert.That(_client.InstantMessages, Has.Count.EqualTo(1));
        }
    }

    /// <summary>The seam of the region's reports (<see cref="HeldSessionReports"/>): nothing a user server does reaches the caller as anything but a plain answer.</summary>
    [TestFixture]
    public class HeldSessionReportsTests
    {
        [Test]
        public void TheAnswersOfTheSeamArePassedOn()
        {
            UUID agent = UUID.Random(), session = UUID.Random();
            HeldSessionReports reports = new HeldSessionReports(
                (a, s, r, t) => a == agent && s == session && r == 42 && t == TimeSpan.FromSeconds(5) ? HeldListing.Stale : HeldListing.NoAnswer,
                (a, s, r, m) => a == agent && s == session && r == 42 && m == "why");

            Assert.That(reports.List(agent, session, 42, TimeSpan.FromSeconds(5)), Is.EqualTo(HeldListing.Stale));
            Assert.That(reports.Ended(agent, session, 42, "why"), Is.True);
            Assert.That(reports.List(UUID.Random(), session, 42, TimeSpan.FromSeconds(5)), Is.EqualTo(HeldListing.NoAnswer));
        }

        [Test]
        public void AnExceptionIsNoAnswerAndNeverEscapes()
        {
            HeldSessionReports reports = new HeldSessionReports((a, s, r, t) => throw new System.Net.WebException("no route"), (a, s, r, m) => throw new TimeoutException());

            Assert.That(reports.List(UUID.Random(), UUID.Random(), 1, TimeSpan.FromSeconds(1)), Is.EqualTo(HeldListing.NoAnswer));
            Assert.That(reports.Ended(UUID.Random(), UUID.Random(), 1, "m"), Is.False);
        }

        [Test]
        public void ANegativeTimeLeftIsReportedAsNone()
        {
            TimeSpan seen = TimeSpan.MaxValue;
            HeldSessionReports reports = new HeldSessionReports((a, s, r, t) => { seen = t; return HeldListing.Listed; }, (a, s, r, m) => true);

            reports.List(UUID.Random(), UUID.Random(), 1, TimeSpan.FromSeconds(-3));

            Assert.That(seen, Is.EqualTo(TimeSpan.Zero));
        }
    }
}

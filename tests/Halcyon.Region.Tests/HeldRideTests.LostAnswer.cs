using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.Framework.Communications.Messages;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Framework.Interfaces;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>An avatar on foot passed on alone whose answer from the region beyond is lost or late, and a slow neighbour (ADR 0048 point 12): the outcome is unknown, never a refusal, and the avatar is never live in two regions.</summary>
    public partial class HeldRideTests
    {
        private sealed class CancelLog
        {
            public readonly List<(CrossingMessageKind Kind, ulong Chain, uint Epoch)> Sent = new List<(CrossingMessageKind, ulong, uint)>();
            public Func<string> Answer = () => "recorded";
            public int Count { get { lock (Sent) return Sent.Count; } }
        }

        private static CancelLog LogTheCancelsOf(Scene scene, int status = 200)
        {
            CancelLog log = new CancelLog();
            scene.CrossingMessageSender = (kind, target, agent, sender, chain, epoch) =>
            {
                lock (log.Sent)
                    log.Sent.Add((kind, chain, epoch));
                string word = log.Answer();
                return Task.FromResult(word == null ? (0, (string)null) : (200, word));
            };
            return log;
        }

        [Test]
        public void AnAnswerThatNeverCameMakesTheRegionBeyondLetGoAndTheAvatarStaysHereAndTheNextOfferIsHigher()
        {
            TheWalkersRegions();
            RecordTheEntriesSent(_scene, (target, entry) => Task.FromResult(HeldAvatarReply.NoAnswer));   // the region beyond took nothing, or its answer is lost: the sender cannot tell
            CancelLog cancels = LogTheCancelsOf(_scene);
            TheWalkerArrivesProvisionally();
            Step(_scene, 2);
            TheWalkerReachesTheEastEdge(_rider, _scene);
            WaitFor(() => EntriesSent == 1 && cancels.Count == 1 && !_rider.IsBeingPassedOnFoot);

            Assert.That(cancels.Sent.Single().Kind, Is.EqualTo(CrossingMessageKind.Cancel));
            Assert.That(cancels.Sent.Single().Epoch, Is.EqualTo(_entriesSent[0].State.AuthorityEpoch), "the crossing the entry carried");
            Assert.That(cancels.Sent.Single().Chain, Is.EqualTo(_entriesSent[0].State.AuthorityChain));
            Assert.That(_rider.PassedOn, Is.False);
            Assert.That(_rider.IsChildAgent, Is.True, "kept inside, as for a refusal");

            Interlocked.Add(ref _provisionalClock, 6_000);
            TheWalkerReachesTheEastEdge(_rider, _scene);
            WaitFor(() => EntriesSent == 2);
            Assert.That(_entriesSent[1].State.AuthorityEpoch, Is.GreaterThan(_entriesSent[0].State.AuthorityEpoch), "the cancel is recorded in the region beyond: an offer with the same epoch would be refused as stale");
        }

        [Test]
        public void WhileTheRegionBeyondCannotBeToldToLetGoThePassOnIsNotSettledAndTheViewerIsNotMadeARootHere()
        {
            TheWalkersRegions();
            RecordTheEntriesSent(_scene, (target, entry) => Task.FromResult(HeldAvatarReply.NoAnswer));
            CancelLog cancels = LogTheCancelsOf(_scene);
            bool reachable = false;
            cancels.Answer = () => reachable ? "recorded" : null;
            TheWalkerArrivesProvisionally();
            Step(_scene, 2);
            TheWalkerReachesTheEastEdge(_rider, _scene);
            WaitFor(() => cancels.Count >= 1);

            Thread arrival = new Thread(() => _client.RaiseCompleteMovement());
            arrival.Start();
            Thread.Sleep(300);   // what must not happen has no event to wait for
            Assert.That(_rider.IsChildAgent, Is.True, "the avatar may be held beyond: it is not made a root here");
            Assert.That(_rider.IsBeingPassedOnFoot, Is.True);

            reachable = true;
            arrival.Join(TimeSpan.FromSeconds(15));
            Assert.That(_rider.IsChildAgent, Is.False, "once the region beyond has let go the viewer's arrival makes the root");
        }

        [Test]
        public void AnEntryThatWasNeverSentBecauseTheRegionCouldNotBeReachedIsARefusalAndAsksNobodyToLetGo()
        {
            TheWalkersRegions();
            RecordTheEntriesSent(_scene, (target, entry) => Task.FromResult(new HeldAvatarReply { NothingSent = true }));
            CancelLog cancels = LogTheCancelsOf(_scene);
            TheWalkerArrivesProvisionally();
            Step(_scene, 2);
            TheWalkerReachesTheEastEdge(_rider, _scene);
            WaitFor(() => EntriesSent == 1 && !_rider.IsBeingPassedOnFoot);
            Settle();

            Assert.That(cancels.Count, Is.EqualTo(0), "nothing went out, so nothing is held beyond");
            Assert.That(_rider.IsBeingPassedOnFoot, Is.False);
        }

        [Test]
        public void ARegionThatAnsweredWithAnErrorAfterTheEntryWentOutIsTreatedAsAnUnknownOutcome()
        {
            TheWalkersRegions();
            RecordTheEntriesSent(_scene, (target, entry) => Task.FromResult(new HeldAvatarReply { Status = 500 }));
            CancelLog cancels = LogTheCancelsOf(_scene);
            TheWalkerArrivesProvisionally();
            Step(_scene, 2);
            TheWalkerReachesTheEastEdge(_rider, _scene);
            WaitFor(() => cancels.Count == 1);

            Assert.That(cancels.Count, Is.EqualTo(1), "a 500 may come after the avatar was taken: the region beyond is told to let go");
        }

        [Test]
        public void ALostTakenAnswerOnTheHeldRouteNeverLeavesTwoLiveCopiesOfTheWalker()
        {
            Scene east = TheWalkersRegions()[1];
            HeldCalls atEast = ReportsOf(east);
            bool heldBeyondWhenTheAnswerWasLost = false;
            RecordTheEntriesSent(_scene, async (target, entry) =>
            {
                await _local.SendHeldAvatar(target, entry);   // the region beyond takes the avatar...
                heldBeyondWhenTheAnswerWasLost = east.GetScenePresence(entry.AgentId)?.IsHeld == true;
                return HeldAvatarReply.NoAnswer;               // ...and its 200 is lost (the 10 s time-out, a reset connection)
            });
            TheWalkerArrivesProvisionally();
            Step(_scene, 2);
            TheWalkerReachesTheEastEdge(_rider, _scene);
            WaitFor(() => EntriesSent == 1);
            Settle();

            // The region beyond held the walker when its answer was lost; the sender then tells it to let go, so that it is no longer held once the pass-on has settled.
            Assert.That(heldBeyondWhenTheAnswerWasLost, Is.True, "precondition: the region beyond held the walker, shown to its viewers");
            ScenePresence atEastRider = east.GetScenePresence(_client.AgentId);

            _client.RaiseCompleteMovement();   // the late viewer reaches the region it was told to cross into

            bool twoCopies = !_rider.IsChildAgent && atEastRider != null && atEastRider.IsHeld;
            TestContext.WriteLine("two live copies: " + twoCopies);

            // and at the region beyond's 30 s the end is read as certain (the first region left answers none), so the live session is reported ended
            east.RiderQuerySender = (handle, agent, session, hops) => Task.FromResult((200, RiderAnswer.NotHere.ToBody()));
            Interlocked.Add(ref _provisionalClock, (long)HeldRules.Timeout.TotalMilliseconds + 1);
            atEastRider?.Update();
            WaitFor(() => east.GetScenePresence(_client.AgentId) == null || !east.GetScenePresence(_client.AgentId).IsHeld);
            Settle();
            TestContext.WriteLine("ended reports: " + atEast.EndedCount + ", root here still: " + !_rider.IsChildAgent);
            Assert.That(twoCopies, Is.False, "two live copies");
            Assert.That(atEast.EndedCount, Is.EqualTo(0), "agent_session_ended for the session of a resident who is a live root in the first holder");
        }

        [Test]
        public void ALostTakenAnswerForAStandingHeldAvatarNeverLeavesItHeldInTwoRegions()
        {
            Scene east = TheWalkersRegions()[1];
            RecordTheEntriesSent(_scene, async (target, entry) =>
            {
                await _local.SendHeldAvatar(target, entry);
                return HeldAvatarReply.NoAnswer;
            });
            ScenePresence held = AHeldWalkerAtTheFirstRegion(_scene, UUID.Random(), 5, 250f, new Vector3(5f, 0f, 0f), out HeldRiderEntry entry);
            Step(_scene, 2);

            TheWalkerReachesTheEastEdge(held, _scene);
            WaitFor(() => EntriesSent == 1);
            Settle();

            ScenePresence atEast = east.GetScenePresence(entry.AgentId);
            Assert.That(held.IsHeld && atEast != null && atEast.IsHeld, Is.False, "held, and shown to the viewers, in both regions at once");
        }

        [Test]
        public void WhileThePassOnIsInFlightTheProvisionalAvatarIsStillKeptInside()
        {
            TheWalkersRegions();
            TaskCompletionSource<HeldAvatarReply> gate = new TaskCompletionSource<HeldAvatarReply>();
            RecordTheEntriesSent(_scene, async (target, entry) => await gate.Task);   // a slow neighbour (the call may take 10 s)
            TheWalkerArrivesProvisionally();
            Step(_scene, 2);
            TheWalkerReachesTheEastEdge(_rider, _scene);
            WaitFor(() => EntriesSent == 1);

            for (int i = 0; i < 20; i++)
            {
                Step(_scene, 5);
                _rider.Update();
            }
            Vector3 at = _rider.PhysicsActor.Position;
            TestContext.WriteLine("character at " + at);
            gate.SetResult(new HeldAvatarReply { Status = 200, Taken = false });
            Assert.That(at.X, Is.LessThan(256f), "crossings.md: a slow region keeps the avatar inside meanwhile, as before");
        }
    }
}

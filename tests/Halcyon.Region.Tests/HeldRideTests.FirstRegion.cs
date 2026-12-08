using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.Framework.Communications.Messages;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// The region the rider's viewer was last live in before the ride was first held travels in the held rider entry and is asked at the 30 s (ADR 0048 point 6, the owner's answer of 2026-12-08), so that the end is certain
    /// only when that very region says the rider is not there. An entry without it keeps the first-hop rule.
    /// </summary>
    public partial class HeldRideTests
    {
        private void TheHolderEndsAtItsTime(Scene scene, ScenePresence held)
        {
            Interlocked.Add(ref _provisionalClock, (long)HeldRules.Timeout.TotalMilliseconds + 1);
            held.Update();
            WaitFor(() => scene.GetScenePresence(held.UUID) == null);
        }

        [Test]
        public void ARideIsHeldWithTheRegionItsViewerWasLiveInAndEveryHopCarriesItUnchanged()
        {
            JoinTheComms();
            Scene second = AddRegion(1001);
            Scene third = AddRegion(1002);
            TheRegionsKnowEachOther(_scene, second, third);
            Accept(5);
            Assert.That(_rider.HeldFirstRegion, Is.EqualTo(_sender), "held first here: the region it came from");

            CrossOn(_scene, second, _vehicle);
            ScenePresence atSecond = second.GetScenePresence(_client.AgentId);
            Assert.That(atSecond.HeldFirstRegion, Is.EqualTo(_sender), "carried, not replaced by the region it was sent by");

            SceneObjectGroup vehicleAtSecond = second.GetSceneObjectPart(_seat.UUID).ParentGroup;
            CrossOn(second, third, vehicleAtSecond);
            Assert.That(third.GetScenePresence(_client.AgentId).HeldFirstRegion, Is.EqualTo(_sender), "and at the next hop");
        }

        [Test]
        public void AtThirtySecondsTheHolderAsksTheFirstRegionNotTheOneThatSentIt()
        {
            JoinTheComms();
            Scene second = AddRegion(1001);
            TheRegionsKnowEachOther(_scene, second);
            HeldCalls atSecond = ReportsOf(second);
            Accept(5);
            CrossOn(_scene, second, _vehicle);
            ScenePresence atSecondRider = second.GetScenePresence(_client.AgentId);
            List<ulong> asked = new List<ulong>();
            second.RiderQuerySender = (handle, agent, session, hops) => { lock (asked) asked.Add(handle); return Task.FromResult((200, "none")); };

            TheHolderEndsAtItsTime(second, atSecondRider);
            WaitFor(() => atSecond.EndedCount > 0);

            Assert.That(asked, Is.EqualTo(new[] { _sender }), "the region its viewer was last live in");
            Assert.That(atSecond.EndedCount, Is.EqualTo(1), "its answer that the rider is not there makes the end certain");
        }

        [Test]
        public void ALostCancelAtTheFirstRegionLeavesTheResidentLiveThereAndTheEndAtTheHolderIsNotCertain()
        {
            // The reviewer's sequence: the first region (A) did not hear that its crossing was taken back and the resident is live there as a root; the ride went on from B to C, and B's pointer leads to C. The old rule
            // asked B, whose answer names C itself, and ended the session of a resident who is live in A. The first region says "held": nothing is ended, nobody is kicked.
            JoinTheComms();
            Scene second = AddRegion(1001);
            TheRegionsKnowEachOther(_scene, second);
            HeldCalls atSecond = ReportsOf(second);
            Accept(5);
            CrossOn(_scene, second, _vehicle);
            ScenePresence atSecondRider = second.GetScenePresence(_client.AgentId);
            ulong secondHandle = second.RegionInfo.RegionHandle;
            List<ulong> asked = new List<ulong>();
            second.RiderQuerySender = (handle, agent, session, hops) =>
            {
                lock (asked)
                    asked.Add(handle);
                return Task.FromResult(handle == _sender ? (200, "held") : (200, "passed " + secondHandle + " abc"));
            };

            TheHolderEndsAtItsTime(second, atSecondRider);

            lock (asked)
                Assert.That(asked, Is.EqualTo(new[] { _sender }), "the first region was asked, and nobody else: with the old rule B's answer, which names the holder, would have ended the session");
            Assert.That(atSecond.EndedCount, Is.EqualTo(0), "the user server is not told the session ended (the query was answered before the presence went, so nothing is left to wait for)");
            Assert.That(atSecondRider.IsHeld, Is.False);
        }

        [Test]
        public void AnEntryWithoutTheFieldKeepsTheFirstHopRuleAndAnEntryWithItAsksThatRegion()
        {
            Scene east = TheWalkersRegions()[1];
            HeldRiderEntry old = StandingEntry(UUID.Random(), UUID.Random(), _scene.RegionInfo.RegionHandle, 5, new Vector3(2f, 128f, 40f), Vector3.Zero, TimeSpan.FromSeconds(12));
            old.FirstRegion = 0;
            HeldRiderEntry carried = StandingEntry(UUID.Random(), UUID.Random(), _scene.RegionInfo.RegionHandle, 5, new Vector3(4f, 128f, 40f), Vector3.Zero, TimeSpan.FromSeconds(12));
            carried.FirstRegion = _sender;
            Assert.That(east.IncomingHeldAvatar(old, out _), Is.True);
            Assert.That(east.IncomingHeldAvatar(carried, out _), Is.True);
            List<(UUID, ulong)> asked = new List<(UUID, ulong)>();
            east.RiderQuerySender = (handle, agent, session, hops) => { lock (asked) asked.Add((agent, handle)); return Task.FromResult((200, "held")); };

            ScenePresence oldHeld = east.GetScenePresence(old.AgentId);
            ScenePresence carriedHeld = east.GetScenePresence(carried.AgentId);
            Interlocked.Add(ref _provisionalClock, (long)HeldRules.Timeout.TotalMilliseconds + 1);
            oldHeld.Update();
            carriedHeld.Update();
            WaitFor(() => east.GetScenePresence(old.AgentId) == null && east.GetScenePresence(carried.AgentId) == null);

            Assert.That(asked.Single(a => a.Item1 == old.AgentId).Item2, Is.EqualTo(_scene.RegionInfo.RegionHandle), "no field: the region that sent it");
            Assert.That(asked.Single(a => a.Item1 == carried.AgentId).Item2, Is.EqualTo(_sender), "the field: the first region");
        }

        [Test]
        public void AWalkersEntryCarriesTheRegionItCrossedFromAsItsFirstRegion()
        {
            Scene east = TheWalkersRegions()[1];
            RecordTheEntriesSent(_scene);
            TheWalkerArrivesProvisionally();
            Step(_scene, 2);
            TheWalkerReachesTheEastEdge(_rider, _scene);
            WaitFor(() => _rider.PassedOn);

            Assert.That(_entriesSent.Single().FirstRegion, Is.EqualTo(_sender), "the walker's viewer is live in the region it crossed from");
            Assert.That(east.GetScenePresence(_client.AgentId).HeldFirstRegion, Is.EqualTo(_sender));
        }
    }
}

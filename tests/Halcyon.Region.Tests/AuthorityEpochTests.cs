using System;
using Halcyon.Framework;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// The authority epoch of a crossing (ADR 0045 point 1, handoff brief 63c-2) and its fallbacks to a region of the previous minor (ADR 0047 point 7): what a region records, what it refuses, and the four cases
    /// of a mixed window: the region entered of this minor with a region left of the previous one (the epoch is 0), the region left of this minor with a region entered of the previous one (no acknowledgement),
    /// a neighbour that lacks the forwarding endpoint (a 404 is not "epoch unknown": <c>ControlsForwardingWindowTests</c>), and a crossing that touches an older region ends the chain.
    /// </summary>
    [TestFixture]
    public class AuthorityEpochTests
    {
        private const ulong Left = 1000UL << 40 | 1001UL << 8;     // any handle: the region that sent the crossing
        private const ulong Other = 1002UL << 40 | 1000UL << 8;
        private const ulong Third = 1003UL << 40 | 1000UL << 8;
        private const ulong Old = 1004UL << 40 | 1000UL << 8;
        private const ulong One = 77UL;      // a chain

        private Scene _scene;
        private MockClientAPI _client;
        private ScenePresence _presence;

        [OneTimeSetUp]
        public void StartThePool()
        {
            // The crossing's acknowledgement is released on the simulator's pool (FireAndForget); a unit test has none until it starts one.
            try { Util.InitThreadPool(Util.PoolSelection.Default, 4); }
            catch (InvalidOperationException) { }
        }

        [SetUp]
        public void SetUp()
        {
            _scene = SceneHelper.CreateFullScene(0, 1000, 1000);
            _client = new MockClientAPI { AgentId = UUID.Random(), Scene = _scene };
            _presence = ControlsTestKit.Present(_scene, _client, child: true);
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(_scene);
        }

        // ---- the record -------------------------------------------------------------------------------------------------------------------

        [Test]
        public void AnAvatarThatLoggedInHoldsNothingAndItsFirstCrossingCarriesTwo()
        {
            AuthorityRecord record = new AuthorityRecord();

            Assert.That(record.Epoch, Is.EqualTo(0u));
            Assert.That(record.NextForSending(Left), Is.EqualTo(2u), "an avatar logged in holds 1; one more");
            Assert.That(record.Epoch, Is.EqualTo(2u), "recorded at once, so that a retry or a crossing back is higher again");
            Assert.That(record.Sender, Is.EqualTo(Left));
            Assert.That(record.NextForSending(Left), Is.EqualTo(3u));
        }

        [Test]
        public void AnEpochHigherThanTheOneHeldIsRecordedWithItsSender()
        {
            AuthorityRecord record = new AuthorityRecord();
            Assert.That(record.TryAccept(2, One, Left), Is.EqualTo(EpochDecision.Accepted));
            Assert.That(record.TryAccept(5, One, Other), Is.EqualTo(EpochDecision.Accepted), "not only the next one: any higher");

            Assert.That(record.Epoch, Is.EqualTo(5u));
            Assert.That(record.Sender, Is.EqualTo(Other));
        }

        [TestCase(5u)]
        [TestCase(4u)]
        [TestCase(1u)]
        public void AnEpochLowerThanOrEqualToTheOneHeldIsRefusedAndTheRecordIsKept(uint late)
        {
            AuthorityRecord record = new AuthorityRecord();
            record.TryAccept(5, One, Left);

            Assert.That(record.TryAccept(late, One, Other), Is.EqualTo(EpochDecision.Stale));

            Assert.That(record.Epoch, Is.EqualTo(5u));
            Assert.That(record.Sender, Is.EqualTo(Left));
        }

        [Test]
        public void ARecordNothingHasTouchedForLongEnoughIsNoRecord()
        {
            // A stale record on a presence that stayed (a child presence of a region the avatar left) must never refuse a fresh chain.
            AuthorityRecord record = new AuthorityRecord();
            long then = System.Diagnostics.Stopwatch.GetTimestamp();
            record.TryAccept(9, One, Left, then);
            long muchLater = then + (long)((AuthorityRecord.Lifetime.TotalSeconds + 1) * System.Diagnostics.Stopwatch.Frequency);

            Assert.That(record.TryAccept(2, One, Other, muchLater), Is.EqualTo(EpochDecision.Accepted));
            Assert.That(record.Epoch, Is.EqualTo(2u));
        }

        // ---- the region entered ---------------------------------------------------------------------------------------------------------

        [Test]
        public void ACrossingWithAHigherEpochIsTakenRecordedAndAcknowledged()
        {
            AgentData update = ControlsTestKit.CrossingUpdate(_client.AgentId, Left, 2);

            Assert.That(_scene.IncomingChildAgentDataUpdate2(update), Is.EqualTo(ChildAgentUpdate2Response.Ok));

            Assert.That(_presence.Authority.Epoch, Is.EqualTo(2u));
            Assert.That(_presence.Authority.Sender, Is.EqualTo(Left));
            Assert.That(update.AuthorityEpochTaken, Is.True, "the answer says so (the header of /agent2/)");
        }

        [TestCase(AgentLocomotionFlags.Crossing)]
        [TestCase(AgentLocomotionFlags.Teleport)]
        public void ACrossingOrTeleportWithALowerOrEqualEpochIsRefusedAndCounted(AgentLocomotionFlags kind)
        {
            Assert.That(_scene.IncomingChildAgentDataUpdate2(ControlsTestKit.CrossingUpdate(_client.AgentId, Left, 7, kind)), Is.EqualTo(ChildAgentUpdate2Response.Ok));

            AgentData same = ControlsTestKit.CrossingUpdate(_client.AgentId, Other, 7, kind);
            AgentData lower = ControlsTestKit.CrossingUpdate(_client.AgentId, Other, 3, kind);

            Assert.That(_scene.IncomingChildAgentDataUpdate2(same), Is.EqualTo(ChildAgentUpdate2Response.AccessDenied), "equal: a repeat");
            Assert.That(_scene.IncomingChildAgentDataUpdate2(lower), Is.EqualTo(ChildAgentUpdate2Response.AccessDenied), "lower: a late one");
            Assert.That(same.AuthorityEpochTaken, Is.False);
            Assert.That(lower.AuthorityEpochTaken, Is.False);
            Assert.That(_presence.Authority.Epoch, Is.EqualTo(7u), "what it held, and who sent it");
            Assert.That(_presence.Authority.Sender, Is.EqualTo(Left));
            Assert.That(_scene.StatsReporter.Measurements.EpochRefused, Is.EqualTo(2));
        }

        [Test]
        public void AnUpdateThatIsNeitherACrossingNorATeleportIsNotComparedWithTheEpoch()
        {
            _scene.IncomingChildAgentDataUpdate2(ControlsTestKit.CrossingUpdate(_client.AgentId, Left, 7));

            AgentData plain = ControlsTestKit.CrossingUpdate(_client.AgentId, Other, 0, flags: 0);

            Assert.That(_scene.IncomingChildAgentDataUpdate2(plain), Is.EqualTo(ChildAgentUpdate2Response.Ok));
            Assert.That(_presence.Authority.Epoch, Is.EqualTo(7u));
        }

        // ---- case 1: this region of this minor, the region left of the previous one ------------------------------------------------------

        [Test]
        public void AnUpdateOfTheOldReleaseHasNoEpochAndIsACrossingOfTodaysKindNeverComparedWithTheEpochHeld()
        {
            // A record of epoch 9 from an earlier crossing between regions of this minor; now a region of the previous minor sends the avatar: epoch 0, which is lower than 9 and must not be refused.
            _scene.IncomingChildAgentDataUpdate2(ControlsTestKit.CrossingUpdate(_client.AgentId, Left, 9));
            AgentData old = ControlsTestKit.CrossingUpdate(_client.AgentId, Other, 0);

            Assert.That(_scene.IncomingChildAgentDataUpdate2(old), Is.EqualTo(ChildAgentUpdate2Response.Ok), "accepted as today");

            Assert.That(old.AuthorityEpochTaken, Is.False, "nothing is acknowledged: there was no epoch to take");
            Assert.That(_presence.Authority.Epoch, Is.EqualTo(0u), "the chain ends: nothing recorded");
            Assert.That(_presence.HasOpenIncomingControlsWindow, Is.False, "no forwarded controls for it");
            Assert.That(_scene.StatsReporter.Measurements.EpochRefused, Is.EqualTo(0));
        }

        // ---- case 2: this region of this minor left, the region entered of the previous one ----------------------------------------------

        [Test]
        public void WithoutTheAcknowledgementTheCrossingEndsTheChainAndNothingIsForwarded()
        {
            ScenePresence leaving = ControlsTestKit.Present(_scene, new MockClientAPI { AgentId = UUID.Random(), Scene = _scene }, child: false);
            AgentData sent = ControlsTestKit.CrossingUpdate(leaving.UUID, Left, leaving.Authority.NextForSending(Left));
            Assert.That(leaving.Authority.Epoch, Is.EqualTo(2u));

            // the answer of a region of the previous minor: 200, no header
            bool forwards = CrossingEpoch.AfterAnswer(leaving, sent, ChildAgentUpdate2Response.Ok);

            Assert.That(forwards, Is.False);
            Assert.That(leaving.Authority.Epoch, Is.EqualTo(0u), "the chain ended: the next crossing between regions of this minor starts a new one");
            Assert.That(leaving.Authority.NextForSending(Left), Is.EqualTo(2u));
        }

        [Test]
        public void WithTheAcknowledgementTheEpochIsKeptAndTheControlsAreForwarded()
        {
            ScenePresence leaving = ControlsTestKit.Present(_scene, new MockClientAPI { AgentId = UUID.Random(), Scene = _scene }, child: false);
            AgentData sent = ControlsTestKit.CrossingUpdate(leaving.UUID, Left, leaving.Authority.NextForSending(Left));
            sent.AuthorityEpochTaken = true;

            Assert.That(CrossingEpoch.AfterAnswer(leaving, sent, ChildAgentUpdate2Response.Ok), Is.True);
            Assert.That(leaving.Authority.Epoch, Is.EqualTo(2u));
        }

        [Test]
        public void ACrossingThatFailedKeepsItsEpochSoARetryIsHigher()
        {
            ScenePresence leaving = ControlsTestKit.Present(_scene, new MockClientAPI { AgentId = UUID.Random(), Scene = _scene }, child: false);
            AgentData sent = ControlsTestKit.CrossingUpdate(leaving.UUID, Left, leaving.Authority.NextForSending(Left));

            Assert.That(CrossingEpoch.AfterAnswer(leaving, sent, ChildAgentUpdate2Response.Error), Is.False);

            Assert.That(leaving.Authority.NextForSending(Left), Is.EqualTo(3u), "the region entered may have taken the first after all: the retry must be higher");
        }

        // ---- case 4: a crossing that touches an older region ends the chain, and the next one starts afresh --------------------------------

        [Test]
        public void AfterAChainEndedTheNextCrossingBetweenRegionsOfThisMinorIsTakenWhateverWasHeldBefore()
        {
            // A (this minor) sent 2 to B and B 3 back to A: A holds 3. Then B sent to an old region and back to a region of this minor: A's own record is forgotten when it sends to an old one.
            AuthorityRecord a = new AuthorityRecord();
            AuthorityRecord b = new AuthorityRecord();
            Assert.That(Cross(a, Left, b), Is.EqualTo(EpochDecision.Accepted));    // A to B: 2
            Assert.That(Cross(b, Other, a), Is.EqualTo(EpochDecision.Accepted));   // B to A: 3

            // B crosses into a region of the previous minor: no acknowledgement; B forgets. The old region sends the avatar on to a region of this minor, epoch 0.
            b.Forget();
            Assert.That(a.TryAccept(0, 0, Other), Is.EqualTo(EpochDecision.Unversioned), "never compared with the 3 held");
            Assert.That(a.Epoch, Is.EqualTo(0u), "the receiving region forgets as well");

            // and the next crossing between regions of this minor is a fresh epoch, accepted by both
            Assert.That(Cross(a, Left, b), Is.EqualTo(EpochDecision.Accepted));
            Assert.That(b.Epoch, Is.EqualTo(2u));
        }

        // ---- the chain: a fresh chain is not refused by a region that still holds a record of the old one (ADR 0047 point 7) ----------------

        /// <summary>One crossing between two regions of this minor: the sender's epoch and chain, the receiver's decision, and the sender's settling of the answer.</summary>
        private static EpochDecision Cross(AuthorityRecord from, ulong fromHandle, AuthorityRecord to)
        {
            uint epoch = from.NextForSending(fromHandle, out ulong chain);
            EpochDecision decision = to.TryAccept(epoch, chain, fromHandle);
            if (decision != EpochDecision.Accepted)
                from.Forget();   // no acknowledgement: what the region left does for any answer without the header
            return decision;
        }

        /// <summary>A crossing into a region of the previous minor: it takes the update and ignores the epoch (no acknowledgement), so the sender forgets.</summary>
        private static void CrossIntoOld(AuthorityRecord from, ulong fromHandle)
        {
            from.NextForSending(fromHandle, out _);
            from.Forget();
        }

        /// <summary>A crossing out of a region of the previous minor: epoch 0, no chain.</summary>
        private static EpochDecision CrossOutOfOld(AuthorityRecord to, ulong oldHandle)
        {
            return to.TryAccept(0, 0, oldHandle);
        }

        [Test]
        public void TheFirstEpochOfAChainCarriesANewNonZeroChain()
        {
            AuthorityRecord record = new AuthorityRecord();
            record.NextForSending(Left, out ulong first);
            Assert.That(first, Is.Not.EqualTo(0UL));
            Assert.That(record.Chain, Is.EqualTo(first));

            record.NextForSending(Left, out ulong second);
            Assert.That(second, Is.EqualTo(first), "the chain goes on while a record is held");

            record.Forget();
            record.NextForSending(Left, out ulong third);
            Assert.That(third, Is.Not.EqualTo(0UL));
            Assert.That(third, Is.Not.EqualTo(first), "a chain that ended is followed by a new one (random: a clash is 2^-64)");
        }

        [Test]
        public void AFreshChainIsTakenByARegionThatStillHoldsAnOldRecord()
        {
            // A, B, C of this minor, D of the previous one, all neighbours. A to B: epoch 2, and both record it. B to D: no acknowledgement, B forgets. D to B: epoch 0, B forgets.
            // B to A: B holds nothing, so the epoch is 2 again, and A still holds 2 from the first crossing: it must not refuse.
            AuthorityRecord a = new AuthorityRecord(), b = new AuthorityRecord();
            Assert.That(Cross(a, Left, b), Is.EqualTo(EpochDecision.Accepted));
            CrossIntoOld(b, Other);
            Assert.That(CrossOutOfOld(b, Old), Is.EqualTo(EpochDecision.Unversioned));

            Assert.That(Cross(b, Other, a), Is.EqualTo(EpochDecision.Accepted), "the crossing succeeds, as it does on 10.0.x");
            Assert.That(a.Epoch, Is.EqualTo(2u), "the new chain's first epoch replaces the record");
        }

        [Test]
        public void AFreshChainAfterALongerRoundThroughAnOldRegionIsTakenToo()
        {
            // A to B to D to C to A: A holds the first chain's 2 from its crossing to B; C never saw the avatar; D is of the previous minor.
            AuthorityRecord a = new AuthorityRecord(), b = new AuthorityRecord(), c = new AuthorityRecord();
            Assert.That(Cross(a, Left, b), Is.EqualTo(EpochDecision.Accepted));     // A to B: 2
            CrossIntoOld(b, Other);                                                 // B to D
            Assert.That(CrossOutOfOld(c, Old), Is.EqualTo(EpochDecision.Unversioned));   // D to C: epoch 0

            Assert.That(Cross(c, Third, a), Is.EqualTo(EpochDecision.Accepted), "C holds nothing: a new chain, epoch 2, and A holds the old 2");
        }

        [Test]
        public void AReceiverThatAnswersWithoutTheHeaderMakesTheSenderForgetAndTheNextChainIsStillTaken()
        {
            // A to B: B records 2. Later A sends again to B, which answers OK without the header (the avatar is root in B, the early return of IncomingChildAgentDataUpdate2): A forgets,
            // starts a new chain at its next crossing, and B, which holds the old chain's record, takes it.
            AuthorityRecord a = new AuthorityRecord(), b = new AuthorityRecord();
            Assert.That(Cross(a, Left, b), Is.EqualTo(EpochDecision.Accepted));

            a.NextForSending(Left, out _);     // sent, answered 200 with no header
            a.Forget();                        // CrossingEpoch.AfterAnswer

            Assert.That(Cross(a, Left, b), Is.EqualTo(EpochDecision.Accepted), "a new chain's 2 against a held 2 of the old chain");
        }

        [Test]
        public void WithinAChainALateUpdateIsStillRefused()
        {
            // A to B (2), B back to A (3): A holds 3 of the chain. A late copy of the first update, 2 of the same chain, arrives at A: refused, and the record is kept.
            AuthorityRecord a = new AuthorityRecord(), b = new AuthorityRecord();
            uint first = a.NextForSending(Left, out ulong chain);
            Assert.That(b.TryAccept(first, chain, Left), Is.EqualTo(EpochDecision.Accepted));
            Assert.That(Cross(b, Other, a), Is.EqualTo(EpochDecision.Accepted));   // 3

            Assert.That(a.TryAccept(first, chain, Left), Is.EqualTo(EpochDecision.Stale), "the late update of the same chain");
            Assert.That(a.TryAccept(3, chain, Other), Is.EqualTo(EpochDecision.Stale), "and a repeat of the 3");
            Assert.That(a.Epoch, Is.EqualTo(3u));
            Assert.That(a.Sender, Is.EqualTo(Other));
        }

        [Test]
        public void AnEpochOfAnotherChainIsRecordedWhateverItsNumber()
        {
            AuthorityRecord record = new AuthorityRecord();
            Assert.That(record.TryAccept(9, 1, Left), Is.EqualTo(EpochDecision.Accepted));

            Assert.That(record.TryAccept(2, 2, Other), Is.EqualTo(EpochDecision.Accepted), "another chain: lower, and still a new chain");
            Assert.That(record.Epoch, Is.EqualTo(2u));
            Assert.That(record.Chain, Is.EqualTo(2UL));
            Assert.That(record.TryAccept(2, 2, Left), Is.EqualTo(EpochDecision.Stale), "within it, the rule is as ever");
        }

        [Test]
        public void ASceneTakesAFreshChainWhoseEpochIsNotHigherThanTheOldOnesAndRefusesALateOneOfTheSameChain()
        {
            Assert.That(_scene.IncomingChildAgentDataUpdate2(ControlsTestKit.CrossingUpdate(_client.AgentId, Left, 2, chain: 11)), Is.EqualTo(ChildAgentUpdate2Response.Ok));

            AgentData fresh = ControlsTestKit.CrossingUpdate(_client.AgentId, Other, 2, chain: 12);
            Assert.That(_scene.IncomingChildAgentDataUpdate2(fresh), Is.EqualTo(ChildAgentUpdate2Response.Ok), "another chain");
            Assert.That(fresh.AuthorityEpochTaken, Is.True);
            Assert.That(_presence.Authority.Sender, Is.EqualTo(Other));

            AgentData late = ControlsTestKit.CrossingUpdate(_client.AgentId, Other, 2, chain: 12);
            Assert.That(_scene.IncomingChildAgentDataUpdate2(late), Is.EqualTo(ChildAgentUpdate2Response.AccessDenied), "the same chain, not higher");
        }
    }
}

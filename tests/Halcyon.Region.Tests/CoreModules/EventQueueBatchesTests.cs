using System.Linq;
using Halcyon.Region.CoreModules.Capabilities;
using LibreMetaverse.StructuredData;
using NUnit.Framework;

namespace Halcyon.Region.Tests.CoreModules
{
    /// <summary>
    /// The event queue's batches (ADR 0030 decision 10): kept until acked, sent again under the same id, and bounded so that a viewer that never acks cannot make the region
    /// grow. The HTTP side is <see cref="EventQueueGetModuleTests"/>.
    /// </summary>
    [TestFixture]
    public class EventQueueBatchesTests
    {
        private static OSD Ev(int n)
        {
            return new OSDMap { { "n", new OSDInteger(n) } };
        }

        private static int[] Numbers(OSDArray events)
        {
            return events.Select(e => ((OSDMap)e)["n"].AsInteger()).ToArray();
        }

        private static OSDArray Take(EventQueueBatches q, out int id, out bool resent)
        {
            OSDArray events;
            Assert.That(q.TryTake(out id, out events, out resent), Is.True, "there was something to send");
            return events;
        }

        [Test]
        public void AFreshQueueHasNothingToSend()
        {
            EventQueueBatches q = new EventQueueBatches(0);
            int id;
            OSDArray events;
            bool resent;

            Assert.That(q.HasWork, Is.False);
            Assert.That(q.TryTake(out id, out events, out resent), Is.False);
        }

        [Test]
        public void ABatchHoldsEverythingInTheFirstQueueThatHasAnythingAndHighPriorityComesFirst()
        {
            EventQueueBatches q = new EventQueueBatches(100);
            q.Enqueue(Ev(1), false);
            q.Enqueue(Ev(2), true);
            q.Enqueue(Ev(3), false);
            q.Enqueue(Ev(4), true);
            int id;
            bool resent;

            OSDArray first = Take(q, out id, out resent);

            Assert.That(Numbers(first), Is.EqualTo(new[] { 2, 4 }));
            Assert.That(id, Is.EqualTo(102), "the id is the running count plus the start, as it always was");
            Assert.That(resent, Is.False);
            Assert.That(q.Pending, Is.EqualTo(2), "the normal events wait for the next batch");
        }

        [Test]
        public void AnUnackedBatchIsTheNextAnswerWhateverElseIsWaiting()
        {
            EventQueueBatches q = new EventQueueBatches(0);
            q.Enqueue(Ev(1), false);
            int id1;
            bool resent;
            Take(q, out id1, out resent);
            q.Enqueue(Ev(2), false);

            q.Acknowledge(null);
            int id2;
            OSDArray again = Take(q, out id2, out resent);

            Assert.That(resent, Is.True);
            Assert.That(id2, Is.EqualTo(id1));
            Assert.That(Numbers(again), Is.EqualTo(new[] { 1 }));
            Assert.That(q.Pending, Is.EqualTo(1));
        }

        [Test]
        public void TheMatchingAckReleasesTheBatchAndTheNextOneIsNew()
        {
            EventQueueBatches q = new EventQueueBatches(0);
            q.Enqueue(Ev(1), false);
            int id1;
            bool resent;
            Take(q, out id1, out resent);
            q.Enqueue(Ev(2), false);

            q.Acknowledge(id1);

            Assert.That(q.InFlight, Is.False);
            int id2;
            OSDArray next = Take(q, out id2, out resent);
            Assert.That(resent, Is.False);
            Assert.That(id2, Is.Not.EqualTo(id1));
            Assert.That(Numbers(next), Is.EqualTo(new[] { 2 }));
        }

        [Test]
        public void AnAckForAnIdNeverSentLeavesTheBatchWhereItWas()
        {
            EventQueueBatches q = new EventQueueBatches(0);
            q.Enqueue(Ev(1), false);
            int id;
            bool resent;
            Take(q, out id, out resent);

            q.Acknowledge(id + 1);
            q.Acknowledge(id - 1);
            q.Acknowledge(int.MinValue);

            Assert.That(q.InFlight, Is.True);
            Assert.That(q.InFlightId, Is.EqualTo(id));
        }

        [Test]
        public void AnAckWithNothingInFlightChangesNothing()
        {
            EventQueueBatches q = new EventQueueBatches(0);
            q.Enqueue(Ev(1), false);

            q.Acknowledge(7);

            Assert.That(q.Pending, Is.EqualTo(1));
            Assert.That(q.InFlight, Is.False);
        }

        [Test]
        public void IdsMayWrapAroundTheEndOfTheIntegerRangeBecauseTheyAreOnlyComparedForEquality()
        {
            EventQueueBatches q = new EventQueueBatches(int.MaxValue - 1);
            q.Enqueue(Ev(1), false);
            q.Enqueue(Ev(2), false);
            q.Enqueue(Ev(3), false);
            int id;
            bool resent;

            OSDArray batch = Take(q, out id, out resent);
            Assert.That(Numbers(batch), Is.EqualTo(new[] { 1, 2, 3 }));
            Assert.That(id, Is.EqualTo(int.MinValue + 1), "wrapped");

            q.Acknowledge(null);
            Assert.That(q.InFlight, Is.True, "an older ack is not mistaken for it after the wrap");

            q.Acknowledge(id);
            Assert.That(q.InFlight, Is.False);

            q.Enqueue(Ev(4), false);
            int next;
            Take(q, out next, out resent);
            Assert.That(next, Is.EqualTo(id + 1));
        }

        [Test]
        public void ABatchThatIsNeverAckedIsGivenUpAfterTheBoundedNumberOfSends()
        {
            EventQueueBatches q = new EventQueueBatches(0, 10, 3);
            // A viewer that acks once, so that it is known to ack.
            q.Enqueue(Ev(0), false);
            int firstId;
            bool resent;
            Take(q, out firstId, out resent);
            q.Acknowledge(firstId);

            q.Enqueue(Ev(1), false);
            int id;
            Take(q, out id, out resent);
            int sends = 1;
            while (true)
            {
                q.Acknowledge(firstId); // the ack it keeps sending is the old one
                if (!q.InFlight)
                    break;
                Take(q, out id, out resent);
                Assert.That(resent, Is.True);
                sends++;
                Assert.That(sends, Is.LessThan(20), "bounded");
            }

            Assert.That(sends, Is.EqualTo(1 + 3), "sent once and sent again three times, then given up");
            Assert.That(q.AbandonedEvents, Is.EqualTo(1));
            Assert.That(q.Legacy, Is.False, "it does ack");
        }

        [Test]
        public void AViewerThatHasNeverAckedGetsItsFirstBatchOneLastTimeAndThenNothingIsKeptForIt()
        {
            EventQueueBatches q = new EventQueueBatches(0);
            q.Enqueue(Ev(1), false);
            int id;
            bool resent;
            Take(q, out id, out resent);

            q.Acknowledge(null);
            Take(q, out id, out resent);
            Assert.That(resent, Is.True, "sent again once, in case the first poll was cut");

            EventQueueBatches.AckOutcome outcome = q.Acknowledge(null); // and it still has not acked what it was sent twice
            Assert.That(q.Legacy, Is.True);
            Assert.That(outcome.BecameLegacy, Is.True, "the caller logs the change");
            Assert.That(outcome.AbandonedEvents, Is.EqualTo(0), "the batch is not given up: a real viewer whose responses were cut still gets it");
            Assert.That(q.HasWork, Is.True);
            OSDArray last = Take(q, out id, out resent);
            Assert.That(resent, Is.True, "the third and last send");
            Assert.That(Numbers(last), Is.EqualTo(new[] { 1 }));
            Assert.That(q.InFlight, Is.False, "and it is released with that send: it is not repeated at a client that does not ack");
            Assert.That(q.AbandonedEvents, Is.EqualTo(0));

            q.Enqueue(Ev(2), false);
            Take(q, out id, out resent);
            Assert.That(q.InFlight, Is.False, "from now on a batch is not kept, as before acks were read");
            Assert.That(q.HasWork, Is.False);
        }

        [Test]
        public void AViewerWhoseFirstTwoResponsesWereLostThenAcksKeepsGettingItsEvents()
        {
            EventQueueBatches q = new EventQueueBatches(0);
            q.Enqueue(Ev(1), false);
            int id;
            bool resent;
            Take(q, out id, out resent); // lost
            q.Acknowledge(null);
            Take(q, out id, out resent); // lost
            q.Acknowledge(null);
            OSDArray third = Take(q, out id, out resent); // arrives
            Assert.That(Numbers(third), Is.EqualTo(new[] { 1 }), "the first batch was not lost");
            Assert.That(q.Legacy, Is.True, "provisionally: nothing has been acked yet");

            EventQueueBatches.AckOutcome outcome = q.Acknowledge(id);

            Assert.That(outcome.LegacyCleared, Is.True, "a viewer that acks is not from before acks");
            Assert.That(q.Legacy, Is.False);

            // from here it is kept as for any viewer that acks: a lost response is sent again
            q.Enqueue(Ev(2), false);
            int id2;
            Take(q, out id2, out resent);
            Assert.That(q.InFlight, Is.True);
            q.Acknowledge(id);
            OSDArray again = Take(q, out id2, out resent);
            Assert.That(resent, Is.True);
            Assert.That(Numbers(again), Is.EqualTo(new[] { 2 }));
        }

        [Test]
        public void AViewerThatAcksOnlyAfterItWasTakenForLegacyIsRestoredByTheAckOfALaterBatch()
        {
            EventQueueBatches q = new EventQueueBatches(0);
            q.Enqueue(Ev(1), false);
            int id;
            bool resent;
            Take(q, out id, out resent);
            q.Acknowledge(null);
            Take(q, out id, out resent);
            q.Acknowledge(null);
            Take(q, out id, out resent); // the third send, lost as well: nothing kept
            Assert.That(q.Legacy, Is.True);

            q.Acknowledge(null);
            q.Enqueue(Ev(2), false);
            int id2;
            Take(q, out id2, out resent);
            q.Acknowledge(id2);

            Assert.That(q.Legacy, Is.False, "it acked a batch the region sent");
        }

        [Test]
        public void AClientThatNeverAcksIsNotRepeatedAtForeverWhateverItSendsAsAck()
        {
            EventQueueBatches q = new EventQueueBatches(0);
            int total = 0;
            for (int n = 1; n <= 6; n++)
            {
                q.Enqueue(Ev(n), false);
                int id;
                bool resent;
                int sends = 0;
                while (true)
                {
                    q.Acknowledge(n % 2 == 0 ? (int?)12345 : null);
                    if (!q.HasWork)
                        break;
                    Take(q, out id, out resent);
                    sends++;
                    Assert.That(sends, Is.LessThan(10), "bounded");
                }

                total += sends;
                if (n > 1)
                    Assert.That(sends, Is.EqualTo(1), "after the first batch each is sent once");
            }

            Assert.That(q.Legacy, Is.True);
            Assert.That(total, Is.EqualTo(3 + 5), "the first batch three times, the others once");
        }

        [Test]
        public void AViewerThatAcksIsNeverTakenForOneThatDoesNot()
        {
            EventQueueBatches q = new EventQueueBatches(0);
            q.Enqueue(Ev(1), false);
            int id;
            bool resent;
            Take(q, out id, out resent);
            q.Acknowledge(id);

            // later, a batch is cut twice in a row
            q.Enqueue(Ev(2), false);
            int id2;
            Take(q, out id2, out resent);
            q.Acknowledge(id);
            Take(q, out id2, out resent);
            q.Acknowledge(id);
            Take(q, out id2, out resent);

            Assert.That(q.Legacy, Is.False);
            Assert.That(q.InFlight, Is.True);
            Assert.That(resent, Is.True);
        }

        [Test]
        public void ThePendingQueueIsBoundedAndDropsTheOldestNormalEventsFirst()
        {
            EventQueueBatches q = new EventQueueBatches(0, 5, 3);
            q.Enqueue(Ev(100), true);
            for (int n = 1; n <= 4; n++)
                Assert.That(q.Enqueue(Ev(n), false), Is.False);
            Assert.That(q.Pending, Is.EqualTo(5));

            Assert.That(q.Enqueue(Ev(5), false), Is.True, "full: the oldest normal event made room");
            Assert.That(q.Enqueue(Ev(6), false), Is.True);

            Assert.That(q.Pending, Is.EqualTo(5), "it never grows past the bound");
            Assert.That(q.DroppedPending, Is.EqualTo(2));
            int id;
            bool resent;
            Assert.That(Numbers(Take(q, out id, out resent)), Is.EqualTo(new[] { 100 }), "high priority kept");
            q.Acknowledge(id);
            Assert.That(Numbers(Take(q, out id, out resent)), Is.EqualTo(new[] { 3, 4, 5, 6 }), "1 and 2 were the oldest");
        }

        [Test]
        public void WhenOnlyHighPriorityEventsWaitTheOldestOfThoseIsDropped()
        {
            EventQueueBatches q = new EventQueueBatches(0, 3, 3);
            for (int n = 1; n <= 5; n++)
                q.Enqueue(Ev(n), true);

            int id;
            bool resent;
            Assert.That(Numbers(Take(q, out id, out resent)), Is.EqualTo(new[] { 3, 4, 5 }));
            Assert.That(q.DroppedPending, Is.EqualTo(2));
        }

        [Test]
        public void AViewerThatNeverPollsCannotGrowTheQueueWithoutBound()
        {
            EventQueueBatches q = new EventQueueBatches(0);

            for (int n = 0; n < EventQueueBatches.DefaultMaxPending * 3; n++)
                q.Enqueue(Ev(n), n % 2 == 0);

            Assert.That(q.Pending, Is.EqualTo(EventQueueBatches.DefaultMaxPending));
        }

        [Test]
        public void ABatchInFlightIsNotCountedAgainstThePendingBoundAndIsOneBatchOnly()
        {
            EventQueueBatches q = new EventQueueBatches(0, 3, 3);
            q.Enqueue(Ev(1), false);
            int id;
            bool resent;
            Take(q, out id, out resent);

            for (int n = 2; n <= 10; n++)
                q.Enqueue(Ev(n), false);

            Assert.That(q.Pending, Is.EqualTo(3));
            Assert.That(Numbers(Take(q, out id, out resent)), Is.EqualTo(new[] { 1 }), "the one batch in flight, and no more than that kept");
        }

        [Test]
        public void ClearForgetsEverythingIncludingTheBatchInFlight()
        {
            EventQueueBatches q = new EventQueueBatches(0);
            q.Enqueue(Ev(1), false);
            int id;
            bool resent;
            Take(q, out id, out resent);
            q.Enqueue(Ev(2), true);

            q.Clear();

            Assert.That(q.HasWork, Is.False);
            Assert.That(q.InFlight, Is.False);
            Assert.That(q.Pending, Is.EqualTo(0));
        }
    }
}

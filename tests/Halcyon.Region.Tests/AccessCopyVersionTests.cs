using System;
using Halcyon.Region.Framework.Scenes;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// The version and the expiry of the copy a region holds of a neighbour (ADR 0050 point 4, handoff brief 63d-c stage C3): a snapshot carries the time its region started and a sequence number that only rises; a push older than
    /// the copy held is dropped, a push from a later start replaces it, the answer to the holder's own check is always taken; a copy not confirmed for 30 s is gone. The clock is driven: no sleeps.
    /// </summary>
    [TestFixture]
    public class AccessCopyVersionTests
    {
        private const ulong Neighbour = 256_000UL << 32 | 256_000UL;
        private long m_clock;
        private AccessCopies m_copies;

        [SetUp]
        public void SetUp()
        {
            m_clock = 1_000_000;
            m_copies = new AccessCopies { Clock = () => m_clock };
        }

        private static AccessSnapshot Snapshot(long started, long sequence)
        {
            return new AccessSnapshot { RegionHandle = Neighbour, FacingX = 1, FacingY = 0, BandX = 0, BandY = 0, BandWidth = 1, BandHeight = 1, StartedUtcTicks = started, Sequence = sequence, CellParcel = new short[] { -1 }, CellGround = new float[] { 20f } };
        }

        private long HeldSequence()
        {
            Assert.That(m_copies.TryGet(Neighbour, out AccessSnapshot held), Is.True);
            return held.Sequence;
        }

        // ---- the version

        [Test]
        public void TheFirstPushIsTaken()
        {
            Assert.That(m_copies.Offer(Neighbour, Snapshot(100, 1)), Is.EqualTo(AccessCopyOffer.Taken));
            Assert.That(HeldSequence(), Is.EqualTo(1));
        }

        [Test]
        public void APushOfALaterSequenceReplacesTheCopy()
        {
            m_copies.Offer(Neighbour, Snapshot(100, 1));

            Assert.That(m_copies.Offer(Neighbour, Snapshot(100, 2)), Is.EqualTo(AccessCopyOffer.Taken));
            Assert.That(HeldSequence(), Is.EqualTo(2));
        }

        [Test]
        public void AnOlderPushIsDroppedAndTheCopyStays()
        {
            m_copies.Offer(Neighbour, Snapshot(100, 5));

            Assert.That(m_copies.Offer(Neighbour, Snapshot(100, 4)), Is.EqualTo(AccessCopyOffer.Older));
            Assert.That(HeldSequence(), Is.EqualTo(5), "a push that arrived late does not undo a newer one");
        }

        [Test]
        public void APushOfTheSameVersionIsTheSameAndConfirmsTheCopy()
        {
            m_copies.Offer(Neighbour, Snapshot(100, 5));
            m_clock += 25_000;

            Assert.That(m_copies.Offer(Neighbour, Snapshot(100, 5)), Is.EqualTo(AccessCopyOffer.Same));

            m_clock += 25_000;
            Assert.That(m_copies.TryGet(Neighbour, out _), Is.True, "the push 25 s ago confirmed it: 50 s after the first, still held");
        }

        [Test]
        public void APushFromALaterStartReplacesTheCopyWhateverItsSequence()
        {
            m_copies.Offer(Neighbour, Snapshot(100, 900));

            Assert.That(m_copies.Offer(Neighbour, Snapshot(200, 1)), Is.EqualTo(AccessCopyOffer.Taken), "the region started again: its sequence began again at 1");
            Assert.That(HeldSequence(), Is.EqualTo(1));
        }

        [Test]
        public void APushFromAnEarlierStartIsDroppedWhateverItsSequence()
        {
            m_copies.Offer(Neighbour, Snapshot(200, 1));

            Assert.That(m_copies.Offer(Neighbour, Snapshot(100, 900)), Is.EqualTo(AccessCopyOffer.Older));
            Assert.That(HeldSequence(), Is.EqualTo(1));
        }

        [Test]
        public void TheAnswerToTheHoldersOwnCheckIsAlwaysTaken()
        {
            m_copies.Offer(Neighbour, Snapshot(200, 9));

            m_copies.Set(Neighbour, Snapshot(100, 1));   // what a check's answer does: the owner's state at that moment, whatever number it carries

            Assert.That(HeldSequence(), Is.EqualTo(1));
            m_copies.TryGetVersion(Neighbour, out long started, out long sequence);
            Assert.That((started, sequence), Is.EqualTo((100L, 1L)));
        }

        [Test]
        public void TheVersionHeldIsWhatTheNextCheckSends()
        {
            Assert.That(m_copies.TryGetVersion(Neighbour, out _, out _), Is.False, "no copy: the holder asks with no version");

            m_copies.Offer(Neighbour, Snapshot(100, 7));

            Assert.That(m_copies.TryGetVersion(Neighbour, out long started, out long sequence), Is.True);
            Assert.That((started, sequence), Is.EqualTo((100L, 7L)));
        }

        // ---- the expiry

        [Test]
        public void ACopyNotConfirmedForThirtySecondsIsGone()
        {
            m_copies.Offer(Neighbour, Snapshot(100, 1));

            m_clock += AccessCopy.ExpirySeconds * 1000 - 1;
            Assert.That(m_copies.TryGet(Neighbour, out _), Is.True, "29.999 s");

            m_clock += 2;
            Assert.That(m_copies.TryGet(Neighbour, out _), Is.False, "30.001 s");
            Assert.That(m_copies.TryGetVersion(Neighbour, out _, out _), Is.False, "an expired copy has no version either: the holder asks for everything");
        }

        [Test]
        public void ConfirmingTheVersionHeldStartsTheThirtySecondsAgain()
        {
            m_copies.Offer(Neighbour, Snapshot(100, 3));

            for (int i = 0; i < 10; i++)
            {
                m_clock += 20_000;
                Assert.That(m_copies.Confirm(Neighbour, 100, 3), Is.True);
            }

            Assert.That(m_copies.TryGet(Neighbour, out _), Is.True, "200 s on, confirmed every 20 s");
        }

        [Test]
        public void ConfirmingAnotherVersionConfirmsNothing()
        {
            m_copies.Offer(Neighbour, Snapshot(100, 3));

            Assert.That(m_copies.Confirm(Neighbour, 100, 4), Is.False);
            Assert.That(m_copies.Confirm(Neighbour, 99, 3), Is.False);
            Assert.That(m_copies.Confirm(Neighbour + 1, 100, 3), Is.False);
            m_clock += AccessCopy.ExpirySeconds * 1000 + 1;
            Assert.That(m_copies.TryGet(Neighbour, out _), Is.False);
        }

        [Test]
        public void AnExpiredCopyIsDroppedFromMemoryAndNothingElseIs()
        {
            m_copies.Offer(Neighbour, Snapshot(100, 1));
            m_clock += 20_000;
            m_copies.Offer(Neighbour + 1, Snapshot(100, 1));
            m_clock += 11_000;

            Assert.That(m_copies.ExpireStale(), Is.EqualTo(1));

            Assert.That(m_copies.TryGet(Neighbour, out _), Is.False);
            Assert.That(m_copies.TryGet(Neighbour + 1, out _), Is.True);
        }

        [Test]
        public void DroppingACopyForgetsItAtOnce()
        {
            m_copies.Offer(Neighbour, Snapshot(100, 1));

            m_copies.Drop(Neighbour);

            Assert.That(m_copies.TryGet(Neighbour, out _), Is.False);
            Assert.That(m_copies.Offer(Neighbour, Snapshot(50, 1)), Is.EqualTo(AccessCopyOffer.Taken), "with nothing held, nothing is older");
        }
    }
}

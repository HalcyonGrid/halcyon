using Halcyon.Region.CoreModules.ServiceConnectors.Interregion;
using LibreMetaverse;
using NUnit.Framework;
using static Halcyon.Region.CoreModules.ServiceConnectors.Interregion.PendingCrossingStore;

namespace Halcyon.Region.Tests
{
    /// <summary>Handoff brief 64 stage b, item 3: the record of object crossings a sender may cancel (bounded, short-lived, single use, exact object and nonce).</summary>
    [TestFixture]
    public class PendingCrossingStoreTests
    {
        private const ulong Handle = 1000UL << 40 | 1000UL << 8;
        private long _now;
        private PendingCrossingStore _store;

        [SetUp]
        public void SetUp()
        {
            _now = 1_000_000;
            _store = new PendingCrossingStore(() => _now);
        }

        [Test]
        public void ACreatedObjectIsDeletedOnceAndOnlyByItsNonce()
        {
            UUID id = UUID.Random();
            Assert.That(_store.BeginCreate(Handle, 5, id), Is.EqualTo(CreateDecision.Proceed));
            Assert.That(_store.CompleteCreate(Handle, 5, id, true), Is.False);

            Assert.That(_store.RequestDelete(Handle, 6, id, true), Is.EqualTo(DeleteDecision.Refused), "another nonce");
            Assert.That(_store.RequestDelete(Handle, 5, UUID.Random(), true), Is.EqualTo(DeleteDecision.Refused), "another object");
            Assert.That(_store.RequestDelete(Handle + 1, 5, id, true), Is.EqualTo(DeleteDecision.Refused), "another region");
            Assert.That(_store.RequestDelete(Handle, 5, id, true), Is.EqualTo(DeleteDecision.DeleteObject));
            Assert.That(_store.RequestDelete(Handle, 5, id, true), Is.EqualTo(DeleteDecision.Refused), "single use: the object is in the region and no record is left");
        }

        [Test]
        public void ARecordExpires()
        {
            UUID id = UUID.Random();
            _store.BeginCreate(Handle, 5, id);
            _store.CompleteCreate(Handle, 5, id, true);

            _now += (long)Lifetime.TotalMilliseconds + 1;

            Assert.That(_store.RequestDelete(Handle, 5, id, true), Is.EqualTo(DeleteDecision.Refused));
            Assert.That(_store.Count, Is.EqualTo(0));
        }

        [Test]
        public void ACancelBeforeTheCreateStopsExactlyThatCreate()
        {
            UUID id = UUID.Random();
            Assert.That(_store.RequestDelete(Handle, 9, id, false), Is.EqualTo(DeleteDecision.Recorded));
            Assert.That(_store.BeginCreate(Handle, 9, UUID.Random()), Is.EqualTo(CreateDecision.Proceed), "another object, same nonce");
            Assert.That(_store.BeginCreate(Handle, 9, id), Is.EqualTo(CreateDecision.Cancelled), "another create with the nonce did not use the record up");
        }

        [Test]
        public void ACancelBeforeTheCreateIsConsumedByTheCreate()
        {
            UUID id = UUID.Random();
            _store.RequestDelete(Handle, 9, id, false);

            Assert.That(_store.BeginCreate(Handle, 9, id), Is.EqualTo(CreateDecision.Cancelled));
            Assert.That(_store.Count, Is.EqualTo(0));
            Assert.That(_store.BeginCreate(Handle, 9, id), Is.EqualTo(CreateDecision.Proceed), "single use");
        }

        [Test]
        public void ACancelWhileTheCreateIsBeingHandledDeletesTheObjectWhenItIsRezzed()
        {
            UUID id = UUID.Random();
            _store.BeginCreate(Handle, 3, id);

            Assert.That(_store.RequestDelete(Handle, 3, id, false), Is.EqualTo(DeleteDecision.CancelInFlight));
            Assert.That(_store.CompleteCreate(Handle, 3, id, true), Is.True, "the rezzed object must now be deleted");
            Assert.That(_store.Count, Is.EqualTo(0));
        }

        [Test]
        public void AFailedCreateLeavesNothingBehind()
        {
            UUID id = UUID.Random();
            _store.BeginCreate(Handle, 3, id);
            _store.CompleteCreate(Handle, 3, id, false);

            Assert.That(_store.Count, Is.EqualTo(0));
        }

        [Test]
        public void AnObjectTheRegionAlreadyHasIsNeverCancelledWithoutItsCrossing()
        {
            Assert.That(_store.RequestDelete(Handle, 1, UUID.Random(), true), Is.EqualTo(DeleteDecision.Refused));
            Assert.That(_store.Count, Is.EqualTo(0), "nothing is added for a refused call");
        }

        [Test]
        public void NoNonceOrNoObjectIsRefusedAndRecordsNothing()
        {
            Assert.That(_store.RequestDelete(Handle, 0, UUID.Random(), false), Is.EqualTo(DeleteDecision.Refused));
            Assert.That(_store.RequestDelete(Handle, 4, UUID.Zero, false), Is.EqualTo(DeleteDecision.Refused));
            Assert.That(_store.Count, Is.EqualTo(0));
        }

        [Test]
        public void TheStoreIsBoundedAndDropsTheOldest()
        {
            for (int i = 1; i <= Capacity + 50; i++)
                _store.RequestDelete(Handle, i, UUID.Random(), false);

            Assert.That(_store.Count, Is.EqualTo(Capacity));
        }
    }
}

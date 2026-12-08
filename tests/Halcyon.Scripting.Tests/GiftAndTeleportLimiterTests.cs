using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>The two throttles of the giving and teleport batch (brief 123 item B3): the transfer throttle of <c>llGiveAgentInventory</c> and <c>llTransferOwnership</c>, and the teleport throttle.</summary>
    [TestFixture]
    public class GiftAndTeleportLimiterTests
    {
        private long m_now;
        private readonly UUID m_region = UUID.Random();

        [SetUp]
        public void SetUp()
        {
            m_now = 1_000_000;
            GiftRateLimiter.Clock = () => m_now;
            TeleportRateLimiter.Clock = () => m_now;
            GiftRateLimiter.Reset();
            TeleportRateLimiter.Reset();
        }

        [TearDown]
        public void TearDown()
        {
            GiftRateLimiter.Clock = null;
            TeleportRateLimiter.Clock = null;
            GiftRateLimiter.Reset();
            TeleportRateLimiter.Reset();
        }

        [Test]
        public void ARecipientGetsAtMostTenOffersAMinuteFromOneOwnerAndTheEleventhCostsNothing()
        {
            UUID owner = UUID.Random(), target = UUID.Random();
            for (int i = 0; i < GiftRateLimiter.MaxPerTarget; i++)
                Assert.That(GiftRateLimiter.TryAcquire(m_region, owner, target), Is.True, "offer " + i);

            Assert.That(GiftRateLimiter.TryAcquire(m_region, owner, target), Is.False, "the eleventh");
            Assert.That(GiftRateLimiter.TryAcquire(m_region, owner, UUID.Random()), Is.True, "another recipient of the same owner still has turns");
            Assert.That(GiftRateLimiter.TryAcquire(m_region, UUID.Random(), target), Is.True, "another owner may offer to the same recipient: one owner cannot use up another's turns");

            m_now += (GiftRateLimiter.WindowSeconds * 1000L) + 1;
            Assert.That(GiftRateLimiter.TryAcquire(m_region, owner, target), Is.True, "a minute later");
        }

        [Test]
        public void AnOwnerMakesAtMostThirtyTransfersAMinuteInARegionWhoeverTheRecipientsAre()
        {
            UUID owner = UUID.Random();
            for (int i = 0; i < GiftRateLimiter.MaxPerOwner; i++)
                Assert.That(GiftRateLimiter.TryAcquire(m_region, owner, UUID.Random()), Is.True, "transfer " + i);

            Assert.That(GiftRateLimiter.TryAcquire(m_region, owner, UUID.Random()), Is.False);
            Assert.That(GiftRateLimiter.TryAcquire(UUID.Random(), owner, UUID.Random()), Is.True, "the limit is the region's");
        }

        [Test]
        public void ARefusedCallTakesNothingSoAScriptThatKeepsTryingCannotExtendItsOwnWait()
        {
            UUID owner = UUID.Random(), target = UUID.Random();
            for (int i = 0; i < GiftRateLimiter.MaxPerTarget; i++)
                GiftRateLimiter.TryAcquire(m_region, owner, target);
            for (int i = 0; i < 100; i++)
            {
                m_now += 500;
                GiftRateLimiter.TryAcquire(m_region, owner, target);
            }

            // 50 seconds of trying later the first ten are 60 s old
            m_now += 11_000;
            Assert.That(GiftRateLimiter.TryAcquire(m_region, owner, target), Is.True);
        }

        [Test]
        public void TheLimiterForgetsWhoHasNotTransferredForAMinute()
        {
            for (int i = 0; i < 50; i++)
                GiftRateLimiter.TryAcquire(m_region, UUID.Random(), UUID.Random());
            Assert.That(GiftRateLimiter.TrackedWindows, Is.GreaterThan(0));

            m_now += GiftRateLimiter.WindowSeconds * 1000L + 2000;
            GiftRateLimiter.TryAcquire(m_region, UUID.Random(), UUID.Random());

            Assert.That(GiftRateLimiter.TrackedWindows, Is.LessThanOrEqualTo(2), "the new pair's two windows only");
        }

        [Test]
        public void FourTeleportsAtOnceThenOneEveryOnePointFourSeconds()
        {
            UUID agent = UUID.Random();
            for (int i = 0; i < TeleportRateLimiter.Capacity; i++)
                Assert.That(TeleportRateLimiter.TryAcquire(m_region, agent, out _), Is.True, "teleport " + i);

            Assert.That(TeleportRateLimiter.TryAcquire(m_region, agent, out bool announce), Is.False, "the fifth");
            Assert.That(announce, Is.True, "the first refusal is the one the script is told of");
        }

        [Test]
        public void AfterTheFirstRefusalTheAvatarIsLockedOutForTenSecondsWhateverTheBucketRefills()
        {
            UUID agent = UUID.Random();
            for (int i = 0; i < TeleportRateLimiter.Capacity; i++)
                TeleportRateLimiter.TryAcquire(m_region, agent, out _);
            Assert.That(TeleportRateLimiter.TryAcquire(m_region, agent, out _), Is.False);

            m_now += 5000;   // three tokens would be back, but this is a lockout
            Assert.That(TeleportRateLimiter.TryAcquire(m_region, agent, out bool again), Is.False);
            Assert.That(again, Is.False, "a refusal inside the lockout is silent");

            m_now += 5001;
            Assert.That(TeleportRateLimiter.TryAcquire(m_region, agent, out _), Is.True, "ten seconds after the first refusal");
        }

        [Test]
        public void ASlowScriptNeverMeetsTheThrottle()
        {
            UUID agent = UUID.Random();
            for (int i = 0; i < 100; i++)
            {
                Assert.That(TeleportRateLimiter.TryAcquire(m_region, agent, out _), Is.True, "teleport " + i);
                m_now += 1500;
            }
        }

        [Test]
        public void TheTeleportThrottleIsPerAvatarAndRegionAndForgetsTheIdle()
        {
            UUID agent = UUID.Random();
            for (int i = 0; i < TeleportRateLimiter.Capacity + 1; i++)
                TeleportRateLimiter.TryAcquire(m_region, agent, out _);

            Assert.That(TeleportRateLimiter.TryAcquire(m_region, UUID.Random(), out _), Is.True, "another avatar");
            Assert.That(TeleportRateLimiter.TryAcquire(UUID.Random(), agent, out _), Is.True, "another region");

            m_now += 60_000;
            TeleportRateLimiter.TryAcquire(m_region, UUID.Random(), out _);
            Assert.That(TeleportRateLimiter.TrackedAvatars, Is.LessThanOrEqualTo(2));
        }
    }
}

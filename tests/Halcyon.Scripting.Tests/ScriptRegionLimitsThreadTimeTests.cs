using System;
using System.Linq;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// The script thread time allowances at the level of <see cref="ScriptRegionLimits"/> (the third round of the re-verification of brief 105 batch S1-2): an owner's own share is honoured when the ceiling is
    /// short, because many owners taking small bites keep the ceiling below the cost of one honest call; the ceiling's debt stays bounded; and the shares of all owners together never exceed what the ceiling
    /// leaves after the pool, so that the region's use stays bounded however many owners ask.
    /// </summary>
    [TestFixture]
    public class ScriptRegionLimitsThreadTimeTests : LslGapFixture
    {
        private long now;
        private ScriptRegionLimits limits;

        [SetUp]
        public void SetUpLimits()
        {
            now = 10_000_000;
            limits = ScriptRegionLimits.For(World);
            limits.Clock = () => now;
        }

        private bool Take(UUID owner, double cost)
        {
            return limits.TryTakeThreadTime(owner, cost, out _);
        }

        /// <summary>Many owners taking small bites from the pool and their shares until the ceiling is short.</summary>
        private void DrainTheCeilingWithSmallBites(int owners)
        {
            UUID[] hogs = Enumerable.Range(0, owners).Select(_ => UUID.Random()).ToArray();
            for (int round = 0; round < 40; round++)
            {
                now += 100;
                foreach (UUID hog in hogs)
                    for (int k = 0; k < 3; k++)
                        Take(hog, 4.2);
            }
        }

        [TestCase(3)]
        [TestCase(20)]
        [TestCase(40)]
        public void AnOwnerWhoHasBeenQuietIsServedAtItsOwnShareWhateverTheSmallBitesOfOthersLeaveOfTheCeiling(int hogs)
        {
            UUID honest = UUID.Random();
            Take(honest, 1.0);   // known to the region, then quiet
            now += 30_000;
            DrainTheCeilingWithSmallBites(hogs);

            Assert.That(Take(honest, 270.0), Is.True, hogs + " hogs taking 4 ms bites keep the ceiling under 270 ms; the honest owner's own share (300 ms) pays for a 4096-bit call all the same");
        }

        [Test]
        public void TheCeilingsDebtIsBoundedWhateverTheOwnersSharesCanPay()
        {
            // A hundred owners, each with a full share of 300 ms: the sum is 30 s. The ceiling lets in its burst and its debt, then refuses even a share.
            double admitted = 0;
            for (int i = 0; i < 100; i++)
                if (Take(UUID.Random(), 270.0))
                    admitted += 270.0;

            Assert.That(admitted, Is.LessThanOrEqualTo(ScriptRegionLimits.CeilingBurstMs + ScriptRegionLimits.CeilingDebtFloorMs + 270.0), "the burst and the debt");
            Assert.That(admitted, Is.GreaterThan(ScriptRegionLimits.CeilingBurstMs), "the shares are used");
        }

        [Test]
        public void AFreshOwnerIsRefusedAtTheDebtFloorAndServedOnceTheCeilingHasRecovered()
        {
            for (int i = 0; i < 100; i++)
                Take(UUID.Random(), 270.0);
            UUID late = UUID.Random();
            Assert.That(Take(late, 270.0), Is.False, "at the floor");

            now += 5_000;   // the ceiling's 500 ms a second: 2500 ms back, out of a debt of 2000 and more

            Assert.That(Take(late, 270.0), Is.True);
        }

        [TestCase(40)]
        [TestCase(100)]
        public void TheSharesOfAllOwnersTogetherAreWhatTheCeilingLeavesAfterThePool(int owners)
        {
            UUID[] all = Enumerable.Range(0, owners).Select(_ => UUID.Random()).ToArray();
            double total = 0;
            for (int second = 0; second < 30; second++)
            {
                now += 1_000;
                foreach (UUID owner in all)
                    for (int k = 0; k < 50; k++)
                        if (Take(owner, 5.0))
                            total += 5.0;
                    // 50 attempts a second of 5 ms: far more than an owner's cap, share or pool
            }

            double ceilingLike = ScriptRegionLimits.CeilingBurstMs + ScriptRegionLimits.CeilingDebtFloorMs + ScriptRegionLimits.CeilingMsPerSecond * 30;
            Assert.That(total, Is.LessThanOrEqualTo(ceilingLike + 500), owners + " owners asking as fast as they can over 30 s: " + total + " ms of thread time at most the ceiling's " + ceilingLike);
            Assert.That(total, Is.GreaterThan(ScriptRegionLimits.CeilingMsPerSecond * 30 * 0.7), "and the region's allowance is used");
        }
    }
}

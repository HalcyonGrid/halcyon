using System;
using Halcyon.Region.CoreModules.Avatar.DisplayNames;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests.CoreModules
{
    /// <summary>
    /// The per-agent request counter the profile and display name capabilities use (brief 20 session A review, item 8): a fixed window that starts at the agent's first request (not on the clock), so
    /// a burst of twice the limit across a boundary is possible and is the documented price of the cheapest limiter; and a table that is swept at most every few seconds, not on every call.
    /// </summary>
    [TestFixture]
    public class AgentRateLimiterTests
    {
        private sealed class FakeTime : TimeProvider
        {
            private long m_ticks;
            public override long TimestampFrequency { get { return 1000; } }
            public override long GetTimestamp() { return m_ticks; }
            public void Advance(TimeSpan by) { m_ticks += (long)(by.TotalSeconds * 1000); }
        }

        [Test]
        public void TheWindowStartsAtTheFirstRequestSoAFloodThatIsFastEnoughNeverStraddlesIt()
        {
            FakeTime time = new FakeTime();
            AgentRateLimiter limiter = new AgentRateLimiter(time);
            UUID agent = UUID.Random();

            time.Advance(TimeSpan.FromSeconds(37));   // wherever the clock is when the agent first asks
            int allowed = 0;
            for (int i = 0; i < 33; i++)
            {
                if (limiter.TryTake(agent, 30))
                    allowed++;
                time.Advance(TimeSpan.FromMilliseconds(500));   // 16 seconds for all of them
            }

            Assert.That(allowed, Is.EqualTo(30), "exactly the limit, whatever the clock says");
        }

        [Test]
        public void ABurstOfTwiceTheLimitAcrossAWindowBoundaryIsPossibleAndThatIsTheDocumentedPrice()
        {
            FakeTime time = new FakeTime();
            AgentRateLimiter limiter = new AgentRateLimiter(time);
            UUID agent = UUID.Random();

            Assert.That(limiter.TryTake(agent, 30), Is.True);   // the first request opens the window
            time.Advance(TimeSpan.FromSeconds(59));
            int allowed = 1;
            for (int i = 0; i < 29; i++)
                if (limiter.TryTake(agent, 30)) allowed++;
            Assert.That(limiter.TryTake(agent, 30), Is.False, "30 in the first window");

            time.Advance(TimeSpan.FromSeconds(2));   // the window is over, two seconds after the thirtieth
            for (int i = 0; i < 30; i++)
                if (limiter.TryTake(agent, 30)) allowed++;

            Assert.That(allowed, Is.EqualTo(60), "twice the limit within three seconds, across the boundary");
        }

        [Test]
        public void TheTableIsSweptAtMostOnceInTheSweepIntervalNotOnEveryCall()
        {
            FakeTime time = new FakeTime();
            AgentRateLimiter limiter = new AgentRateLimiter(time);

            for (int i = 0; i < 600; i++)
                limiter.TryTake(UUID.Random(), 5);
            Assert.That(limiter.Count, Is.EqualTo(600));
            int sweeps = limiter.SweepCount;

            time.Advance(TimeSpan.FromSeconds(61));   // all 600 are old now
            UUID busy = UUID.Random();
            for (int i = 0; i < 2000; i++)
                limiter.TryTake(busy, 5);

            Assert.That(limiter.SweepCount - sweeps, Is.EqualTo(1), "one sweep for two thousand calls");
            Assert.That(limiter.Count, Is.EqualTo(1), "the old entries went with it");

            // Above the threshold again, but inside the interval of the last sweep: no sweep, however many calls.
            for (int i = 0; i < 600; i++)
                limiter.TryTake(UUID.Random(), 5);
            for (int i = 0; i < 200; i++)
                limiter.TryTake(busy, 5);
            Assert.That(limiter.SweepCount - sweeps, Is.EqualTo(1), "no second sweep inside the interval");
            Assert.That(limiter.Count, Is.EqualTo(601));

            // Past the interval (and past the window), the next call sweeps again.
            time.Advance(TimeSpan.FromSeconds(61));
            limiter.TryTake(busy, 5);
            Assert.That(limiter.SweepCount - sweeps, Is.EqualTo(2));
            Assert.That(limiter.Count, Is.EqualTo(1));
        }

        [Test]
        public void ARequestOfSeveralEntriesIsCountedWholeOrNotAtAll()
        {
            FakeTime time = new FakeTime();
            AgentRateLimiter limiter = new AgentRateLimiter(time);
            UUID agent = UUID.Random();

            Assert.That(limiter.TryTake(agent, 10, 6), Is.True, "six of ten");
            Assert.That(limiter.TryTake(agent, 10, 5), Is.False, "five more would be eleven: refused");
            Assert.That(limiter.TryTake(agent, 10, 4), Is.True, "and nothing of the refused five was counted: four more make exactly ten");
            Assert.That(limiter.TryTake(agent, 10), Is.False, "the window is full");

            time.Advance(TimeSpan.FromSeconds(61));
            Assert.That(limiter.TryTake(agent, 10, 11), Is.False, "more than the limit in one request never fits, even in a fresh window");
            Assert.That(limiter.TryTake(agent, 10, 10), Is.True);
        }
    }
}

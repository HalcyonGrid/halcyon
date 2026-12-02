using System;

namespace Halcyon.InventoryServer.Tests
{
    /// <summary>A clock the test moves: wall time for the leases, and a monotonic timestamp for the cache bounds.</summary>
    public sealed class ManualTimeProvider : TimeProvider
    {
        private DateTimeOffset m_utc = new DateTimeOffset(2026, 11, 17, 12, 0, 0, TimeSpan.Zero);
        private long m_ticks;

        public override DateTimeOffset GetUtcNow()
        {
            return m_utc;
        }

        public override long TimestampFrequency
        {
            get { return TimeSpan.TicksPerSecond; }
        }

        public override long GetTimestamp()
        {
            return m_ticks;
        }

        public void Advance(TimeSpan by)
        {
            m_utc += by;
            m_ticks += by.Ticks;
        }
    }
}

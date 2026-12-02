using System;

namespace Halcyon.AdminApi.Tests
{
    /// <summary>A clock a test moves by hand. Timers still run on the real clock (the memory store's sweep is not needed by tests).</summary>
    internal sealed class ManualClock : TimeProvider
    {
        private readonly object m_lock = new object();
        private DateTimeOffset m_now;

        public ManualClock(DateTimeOffset start)
        {
            m_now = start;
        }

        public override DateTimeOffset GetUtcNow()
        {
            lock (m_lock)
                return m_now;
        }

        public void Advance(TimeSpan by)
        {
            lock (m_lock)
                m_now += by;
        }
    }

    /// <summary>The real clock, off by a fixed amount: a process whose clock is behind or ahead of the RESP server's.</summary>
    internal sealed class SkewedClock : TimeProvider
    {
        private readonly TimeSpan m_offset;

        public SkewedClock(TimeSpan offset)
        {
            m_offset = offset;
        }

        public override DateTimeOffset GetUtcNow()
        {
            return TimeProvider.System.GetUtcNow() + m_offset;
        }
    }
}

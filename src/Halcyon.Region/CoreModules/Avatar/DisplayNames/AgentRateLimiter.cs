// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Generic;
using LibreMetaverse;

namespace Halcyon.Region.CoreModules.Avatar.DisplayNames
{
    /// <summary>
    /// A count of requests per agent in a fixed window (a minute unless the constructor says otherwise): the cheapest bound on what one viewer can ask of a capability that reads or writes the database.
    /// The window starts at the agent's first request, not on the clock, and the next starts at the first request after it ends. <b>So an agent can make twice the limit within a few seconds</b>, the last
    /// requests of one window and the first of the next: a sliding window would stop that and costs a list of times per agent; the limits here guard the database and storage against floods, not against a burst of two. Memory is
    /// one small entry per agent that asked in the last window: when the table is past a few hundred entries, entries older than a window are dropped, at most once every <see cref="SweepInterval"/>, so a busy
    /// capability does not scan the table on every call. An agent is not forgotten when it leaves, so a new circuit does not reset it. A limiter is per region instance: an agent that visits another region has a fresh count there.
    /// </summary>
    public sealed class AgentRateLimiter
    {
        private const int PruneAbove = 512;

        /// <summary>The shortest time between two sweeps of the table.</summary>
        public static readonly TimeSpan SweepInterval = TimeSpan.FromSeconds(10);

        private readonly object m_lock = new object();
        private readonly Dictionary<UUID, (long Start, int Count)> m_windows = new Dictionary<UUID, (long, int)>();
        private readonly TimeProvider m_time;
        private readonly TimeSpan m_window;
        private long m_lastSweep;
        private int m_sweeps;

        /// <summary>How many agents the table holds (for tests and diagnostics).</summary>
        public int Count { get { lock (m_lock) return m_windows.Count; } }

        /// <summary>How many sweeps of the table have run.</summary>
        public int SweepCount { get { lock (m_lock) return m_sweeps; } }

        public AgentRateLimiter() : this(TimeProvider.System) { }

        public AgentRateLimiter(TimeProvider time) : this(time, TimeSpan.FromMinutes(1)) { }

        public AgentRateLimiter(TimeProvider time, TimeSpan window)
        {
            m_time = time;
            m_window = window;
        }

        /// <summary>Counts one request of <paramref name="agent"/>; false when it is the <paramref name="limit"/>+1th or later in the window (it is not counted then).</summary>
        public bool TryTake(UUID agent, int limit)
        {
            return TryTake(agent, limit, 1);
        }

        /// <summary>
        /// Counts <paramref name="count"/> requests of <paramref name="agent"/> at once (a capability that is charged per entry of a request): all of them or none. False, and nothing counted, when they
        /// would take the agent past <paramref name="limit"/> in the window.
        /// </summary>
        public bool TryTake(UUID agent, int limit, int count)
        {
            long now = m_time.GetTimestamp();
            long window = (long)(m_window.TotalSeconds * m_time.TimestampFrequency);

            lock (m_lock)
            {
                if (m_windows.Count > PruneAbove && now - m_lastSweep >= (long)(SweepInterval.TotalSeconds * m_time.TimestampFrequency))
                {
                    m_lastSweep = now;
                    m_sweeps++;
                    List<UUID> old = new List<UUID>();
                    foreach (KeyValuePair<UUID, (long Start, int Count)> pair in m_windows)
                        if (now - pair.Value.Start >= window)
                            old.Add(pair.Key);
                    foreach (UUID id in old)
                        m_windows.Remove(id);
                }

                if (!m_windows.TryGetValue(agent, out (long Start, int Count) entry) || now - entry.Start >= window)
                    entry = (now, 0);

                if (entry.Count + (long)count > limit)
                {
                    m_windows[agent] = entry;
                    return false;
                }

                m_windows[agent] = (entry.Start, entry.Count + count);
                return true;
            }
        }
    }
}

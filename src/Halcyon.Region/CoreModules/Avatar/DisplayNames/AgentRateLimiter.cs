// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Generic;
using LibreMetaverse;

namespace Halcyon.Region.CoreModules.Avatar.DisplayNames
{
    /// <summary>
    /// A count of requests per agent in a fixed window (a minute unless the constructor says otherwise): the cheapest bound on what one viewer can ask of a capability that reads or writes the database. Memory is one small entry
    /// per agent that asked in the last minute (old entries are dropped when the table grows past a few hundred). An agent is not forgotten when it leaves, so a new circuit does not reset it.
    /// </summary>
    public sealed class AgentRateLimiter
    {
        private const int PruneAbove = 512;

        private readonly object m_lock = new object();
        private readonly Dictionary<UUID, (long Start, int Count)> m_windows = new Dictionary<UUID, (long, int)>();
        private readonly TimeProvider m_time;
        private readonly TimeSpan m_window;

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
            long now = m_time.GetTimestamp();
            long window = (long)(m_window.TotalSeconds * m_time.TimestampFrequency);

            lock (m_lock)
            {
                if (m_windows.Count > PruneAbove)
                {
                    List<UUID> old = new List<UUID>();
                    foreach (KeyValuePair<UUID, (long Start, int Count)> pair in m_windows)
                        if (now - pair.Value.Start >= window)
                            old.Add(pair.Key);
                    foreach (UUID id in old)
                        m_windows.Remove(id);
                }

                if (!m_windows.TryGetValue(agent, out (long Start, int Count) entry) || now - entry.Start >= window)
                    entry = (now, 0);

                if (entry.Count >= limit)
                {
                    m_windows[agent] = entry;
                    return false;
                }

                m_windows[agent] = (entry.Start, entry.Count + 1);
                return true;
            }
        }
    }
}

// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Generic;
using LibreMetaverse;

namespace Halcyon.Region.CoreModules.Avatar.DisplayNames
{
    /// <summary>
    /// The one lookup of an account's names that the region's scripts use (<c>llGetDisplayName</c>, <c>llRequestDisplayName</c>, <c>llRequestUsername</c>), so that a script and the
    /// <c>GetDisplayNames</c> capability answer from the same record (<see cref="AgentNames"/>: the legacy name, the stored display name, and what <see cref="AgentNames.EffectiveDisplayName"/> makes of them).
    /// It keeps what it read for <see cref="Seconds"/> seconds, in a memory that never holds more than <see cref="MaxEntries"/> names (two generations of half that: when the newer is full the older is
    /// dropped), because <c>llGetDisplayName</c> is called often and a script must not cost a database read each time. Misses (an id that is no account) are kept too, so asking about a made-up id
    /// repeatedly is one read. A change made through this region's capability <see cref="Forget"/>s the name at once; a change made in another region is seen here within <see cref="Seconds"/>.
    /// The reading itself is a delegate (the <see cref="DisplayNameStore"/> in the region, a table of accounts in a test), not an interface: there is one kind of store.
    /// </summary>
    public sealed class DisplayNameDirectory
    {
        /// <summary>The most names kept.</summary>
        public const int DefaultMaxEntries = 2048;

        /// <summary>How long a name read is kept before it is read again.</summary>
        public const int DefaultSeconds = 30;

        private struct Entry
        {
            public AgentNames Names;
            public long ExpiresAt;
        }

        private readonly Func<UUID, AgentNames> m_load;
        private readonly Func<long> m_clock;
        private readonly int m_generation;
        private readonly long m_milliseconds;
        private readonly object m_lock = new object();
        private Dictionary<UUID, Entry> m_current = new Dictionary<UUID, Entry>();
        private Dictionary<UUID, Entry> m_previous = new Dictionary<UUID, Entry>();

        /// <param name="load">Reads one account's names: null when there is no such account. May throw; nothing is kept then.</param>
        /// <param name="clockMilliseconds">A monotonic clock in milliseconds (a test's own; the process's tick count by default).</param>
        public DisplayNameDirectory(Func<UUID, AgentNames> load, Func<long> clockMilliseconds = null, int maxEntries = DefaultMaxEntries, int seconds = DefaultSeconds)
        {
            m_load = load ?? throw new ArgumentNullException(nameof(load));
            m_clock = clockMilliseconds ?? (() => Environment.TickCount64);
            MaxEntries = Math.Max(2, maxEntries);
            Seconds = Math.Max(1, seconds);
            m_generation = MaxEntries / 2;
            m_milliseconds = Seconds * 1000L;
        }

        public int MaxEntries { get; }

        public int Seconds { get; }

        /// <summary>How many names (and misses) are kept now.</summary>
        public int Count
        {
            get { lock (m_lock) return m_current.Count + m_previous.Count; }
        }

        /// <summary>
        /// One account's names, or null when there is no such account (or the id is the null id, which is never asked). Reads the store when the name is not kept or its time is up; an exception from the
        /// store reaches the caller and is not kept.
        /// </summary>
        public AgentNames Get(UUID id)
        {
            if (id == UUID.Zero)
                return null;

            long now = m_clock();
            lock (m_lock)
            {
                if (m_current.TryGetValue(id, out Entry entry) && entry.ExpiresAt > now)
                    return entry.Names;

                if (m_previous.TryGetValue(id, out entry) && entry.ExpiresAt > now)
                {
                    Keep(id, entry);
                    return entry.Names;
                }
            }

            // Read outside the lock: a slow database holds up only this call, not every script in the region.
            AgentNames names = m_load(id);
            lock (m_lock)
                Keep(id, new Entry { Names = names, ExpiresAt = now + m_milliseconds });
            return names;
        }

        /// <summary>Drops what is kept for an account, so that the next <see cref="Get"/> reads it: its name has just changed.</summary>
        public void Forget(UUID id)
        {
            lock (m_lock)
            {
                m_current.Remove(id);
                m_previous.Remove(id);
            }
        }

        // Called with the lock held.
        private void Keep(UUID id, Entry entry)
        {
            if (m_current.Count >= m_generation && !m_current.ContainsKey(id))
            {
                m_previous = m_current;
                m_current = new Dictionary<UUID, Entry>();
            }

            m_current[id] = entry;
            m_previous.Remove(id);
        }
    }
}

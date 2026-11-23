using System;
using System.Collections.Generic;
using LibreMetaverse;

namespace Halcyon.Framework.Communications.Services
{
    /// <summary>
    /// How often the user server's <c>check_auth_session</c> may flush one avatar's cached profile (handoff brief 64 follow-up, item 6). A session that does not match makes the check flush the
    /// avatar's cache and ask again, because the session may have been made by another copy of the user server (the flush makes the second check read the database). A caller who holds the grid key
    /// and names a real avatar id with invented sessions made that a profile reload each. Now an avatar is flushed once per <see cref="WindowSeconds"/>; inside the window a mismatch is refused on
    /// the first check, with the same answer. The table of avatars is bounded: when it is full, entries whose window has passed go, and if none has the flush is refused rather than the table grown.
    /// </summary>
    public sealed class SessionFlushLimiter
    {
        /// <summary>One flush per avatar in this many seconds.</summary>
        public const int WindowSeconds = 3;

        /// <summary>The most avatars the table holds (a 16-byte id and a timestamp each: about 200 KiB at the bound).</summary>
        public const int MaxAvatars = 4096;

        private readonly TimeProvider m_time;
        private readonly Dictionary<UUID, long> m_flushed = new Dictionary<UUID, long>();
        private readonly object m_lock = new object();

        public SessionFlushLimiter() : this(TimeProvider.System) { }

        public SessionFlushLimiter(TimeProvider time)
        {
            m_time = time ?? throw new ArgumentNullException(nameof(time));
        }

        /// <summary>How many avatars the table holds.</summary>
        public int Count
        {
            get { lock (m_lock) { return m_flushed.Count; } }
        }

        /// <summary>True, and the flush is recorded, when this avatar may be flushed now.</summary>
        public bool TryFlush(UUID avatar)
        {
            long now = m_time.GetTimestamp();
            lock (m_lock)
            {
                if (m_flushed.TryGetValue(avatar, out long last))
                {
                    if (m_time.GetElapsedTime(last, now).TotalSeconds < WindowSeconds)
                        return false;
                }
                else if (m_flushed.Count >= MaxAvatars)
                {
                    List<UUID> expired = new List<UUID>();
                    foreach (KeyValuePair<UUID, long> entry in m_flushed)
                    {
                        if (m_time.GetElapsedTime(entry.Value, now).TotalSeconds >= WindowSeconds)
                            expired.Add(entry.Key);
                    }
                    foreach (UUID id in expired)
                        m_flushed.Remove(id);

                    if (m_flushed.Count >= MaxAvatars)
                        return false;
                }

                m_flushed[avatar] = now;
                return true;
            }
        }
    }
}

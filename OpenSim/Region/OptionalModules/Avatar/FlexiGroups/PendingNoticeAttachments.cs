using System;
using System.Collections.Generic;
using LibreMetaverse;

namespace OpenSim.Region.OptionalModules.Avatar.FlexiGroups
{
    /// <summary>
    /// The notices with an attachment that this process has told a member about and not yet heard an answer to: the notice
    /// IM's random session id, which the viewer's accept or decline carries back, to the notice and the member it was sent to.
    /// Bounded (brief 38, decision 11): at most <see cref="DefaultCapacity"/> entries, the oldest going first, and no entry
    /// older than <see cref="DefaultLifetime"/>. Per process; a member who moves to another process asks again from the
    /// group's notice list. An entry answers only to the member it was made for, so a session id that leaks is no right to the
    /// notice.
    /// </summary>
    internal sealed class PendingNoticeAttachments
    {
        public const int DefaultCapacity = 1000;
        public static readonly TimeSpan DefaultLifetime = TimeSpan.FromHours(24);

        private sealed class Entry
        {
            public UUID Notice;
            public UUID Agent;
            public DateTime Added;
            public LinkedListNode<Guid> Position;
        }

        private readonly int m_capacity;
        private readonly TimeSpan m_lifetime;
        private readonly Func<DateTime> m_clock;
        private readonly Dictionary<Guid, Entry> m_entries = new Dictionary<Guid, Entry>();
        private readonly LinkedList<Guid> m_order = new LinkedList<Guid>();   // oldest first: entries are added with a clock that does not go back

        public PendingNoticeAttachments(int capacity, TimeSpan lifetime, Func<DateTime> clock)
        {
            m_capacity = capacity;
            m_lifetime = lifetime;
            m_clock = clock;
        }

        public PendingNoticeAttachments() : this(DefaultCapacity, DefaultLifetime, () => DateTime.UtcNow)
        {
        }

        public int Count
        {
            get
            {
                lock (m_entries)
                {
                    DropExpired();
                    return m_entries.Count;
                }
            }
        }

        public void Add(Guid session, UUID notice, UUID agent)
        {
            lock (m_entries)
            {
                DropExpired();
                Forget(session);

                while (m_entries.Count >= m_capacity && m_order.First != null)
                    Forget(m_order.First.Value);

                Entry entry = new Entry { Notice = notice, Agent = agent, Added = m_clock() };
                entry.Position = m_order.AddLast(session);
                m_entries[session] = entry;
            }
        }

        /// <summary>Takes the entry out when it is there, not too old and was made for this agent.</summary>
        public bool TryTake(Guid session, UUID agent, out UUID notice)
        {
            lock (m_entries)
            {
                DropExpired();
                if (m_entries.TryGetValue(session, out Entry entry) && entry.Agent == agent)
                {
                    notice = entry.Notice;
                    Forget(session);
                    return true;
                }
            }

            notice = UUID.Zero;
            return false;
        }

        /// <summary>Takes the entry out (a decline) when it is there and was made for this agent.</summary>
        public bool Remove(Guid session, UUID agent)
        {
            lock (m_entries)
            {
                DropExpired();
                if (m_entries.TryGetValue(session, out Entry entry) && entry.Agent == agent)
                {
                    Forget(session);
                    return true;
                }
            }

            return false;
        }

        private void Forget(Guid session)
        {
            if (m_entries.TryGetValue(session, out Entry entry))
            {
                m_order.Remove(entry.Position);
                m_entries.Remove(session);
            }
        }

        private void DropExpired()
        {
            DateTime cutoff = m_clock() - m_lifetime;
            while (m_order.First != null && m_entries[m_order.First.Value].Added < cutoff)
                Forget(m_order.First.Value);
        }
    }
}

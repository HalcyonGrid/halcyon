using System;
using System.Collections.Generic;
using LibreMetaverse;

namespace Halcyon.Region.Framework.Scenes
{
    /// <summary>
    /// What a region remembers of the riders a region entered refused at its gate (ADR 0050 point 7): for <see cref="AccessCopy.RefusalMemorySeconds"/>, or until the copy of that neighbour has a new version, the avatar gets no
    /// ride-along towards it. In memory, ids and times only.
    /// </summary>
    public sealed class RideAlongRefusals
    {
        private readonly struct Refusal
        {
            public Refusal(long at, bool hasVersion, long started, long sequence)
            {
                At = at;
                HasVersion = hasVersion;
                Started = started;
                Sequence = sequence;
            }

            public readonly long At;
            public readonly bool HasVersion;
            public readonly long Started;
            public readonly long Sequence;
        }

        private readonly AccessCopies m_copies;
        private readonly Dictionary<(UUID, ulong), Refusal> m_refused = new Dictionary<(UUID, ulong), Refusal>();

        public RideAlongRefusals(AccessCopies copies)
        {
            m_copies = copies;
        }

        /// <summary>The neighbour's gate refused the avatar now.</summary>
        public void Remember(UUID avatar, ulong neighbour)
        {
            long now = m_copies.NowMilliseconds;
            bool has = m_copies.TryGetVersion(neighbour, out long started, out long sequence);
            lock (m_refused)
            {
                Forget(now);
                m_refused[(avatar, neighbour)] = new Refusal(now, has, started, sequence);
            }
        }

        /// <summary>Whether the avatar was refused by that neighbour and the memory still holds.</summary>
        public bool IsRefused(UUID avatar, ulong neighbour)
        {
            long now = m_copies.NowMilliseconds;
            lock (m_refused)
            {
                if (!m_refused.TryGetValue((avatar, neighbour), out Refusal refusal))
                    return false;

                if (now - refusal.At >= AccessCopy.RefusalMemorySeconds * 1000L)
                {
                    m_refused.Remove((avatar, neighbour));
                    return false;
                }

                // A new version of the neighbour's copy (a push, or the answer to the holder's own check that says something changed) is a new fact: the refusal was of the old one.
                bool has = m_copies.TryGetVersion(neighbour, out long started, out long sequence);
                if (has != refusal.HasVersion || (has && (started != refusal.Started || sequence != refusal.Sequence)))
                {
                    m_refused.Remove((avatar, neighbour));
                    return false;
                }

                return true;
            }
        }

        private void Forget(long now)
        {
            if (m_refused.Count < 64)
                return;
            List<(UUID, ulong)> old = null;
            foreach (KeyValuePair<(UUID, ulong), Refusal> pair in m_refused)
            {
                if (now - pair.Value.At >= AccessCopy.RefusalMemorySeconds * 1000L)
                    (old ?? (old = new List<(UUID, ulong)>())).Add(pair.Key);
            }
            if (old != null)
                foreach ((UUID, ulong) key in old)
                    m_refused.Remove(key);
        }
    }
}

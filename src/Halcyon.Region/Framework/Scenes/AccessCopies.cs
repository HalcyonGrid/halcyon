using System.Collections.Concurrent;

namespace Halcyon.Region.Framework.Scenes
{
    /// <summary>
    /// The copies of access data this region holds of its neighbours (ADR 0050 point 4), one snapshot per neighbour, by that neighbour's region handle. In memory only: nothing here is stored, sent to a log or
    /// kept across a restart. This stage only holds what it is given; the route, the pushes, the version checks and the expiry that fill and empty it are stage C3.
    /// </summary>
    public sealed class AccessCopies
    {
        private readonly ConcurrentDictionary<ulong, AccessSnapshot> m_copies = new ConcurrentDictionary<ulong, AccessSnapshot>();

        /// <summary>Holds the snapshot as the copy of that neighbour, in place of any it held.</summary>
        public void Set(ulong neighbourHandle, AccessSnapshot snapshot)
        {
            m_copies[neighbourHandle] = snapshot;
        }

        /// <summary>The copy held of that neighbour, if there is one.</summary>
        public bool TryGet(ulong neighbourHandle, out AccessSnapshot snapshot)
        {
            return m_copies.TryGetValue(neighbourHandle, out snapshot);
        }

        /// <summary>Forgets the copy of that neighbour: with no copy the answer is "refused".</summary>
        public void Drop(ulong neighbourHandle)
        {
            m_copies.TryRemove(neighbourHandle, out _);
        }
    }
}

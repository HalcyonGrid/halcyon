using System;
using System.Collections.Concurrent;

namespace Halcyon.Region.Framework.Scenes
{
    /// <summary>What <see cref="AccessCopies.Offer"/> did with a snapshot a neighbour pushed.</summary>
    public enum AccessCopyOffer
    {
        /// <summary>It is newer than the copy held (or there was none), and replaced it.</summary>
        Taken,

        /// <summary>It is the version already held: the copy is confirmed and nothing else changed.</summary>
        Same,

        /// <summary>It is older than the copy held, and was dropped.</summary>
        Older,
    }

    /// <summary>
    /// The copies of access data this region holds of its neighbours (ADR 0050 point 4), one snapshot per neighbour, by that neighbour's region handle. In memory only: nothing here is stored, sent to a log or kept across
    /// a restart. A snapshot carries the time its region started and a sequence number that only rises: a push older than the copy held is dropped, a push from a later start replaces it, and the answer to the holder's own
    /// check is always taken (<see cref="Set"/>). A copy not confirmed for <see cref="AccessCopy.ExpirySeconds"/> is gone: <see cref="TryGet"/> does not find it, and with no copy the answer to "may it stand there" is "no".
    /// The clock is a number of milliseconds that only rises (<see cref="Clock"/>), so that a test drives it.
    /// </summary>
    public sealed class AccessCopies
    {
        private sealed class Held
        {
            public AccessSnapshot Snapshot;
            public long ConfirmedAt;
        }

        private readonly object m_lock = new object();
        private readonly ConcurrentDictionary<ulong, Held> m_copies = new ConcurrentDictionary<ulong, Held>();

        public AccessCopies()
        {
            Clock = () => Environment.TickCount64;
        }

        /// <summary>The time, in milliseconds, that only rises. Tests set it.</summary>
        public Func<long> Clock { get; set; }

        /// <summary>The time now on <see cref="Clock"/>.</summary>
        public long NowMilliseconds
        {
            get { return Clock(); }
        }

        /// <summary>Holds the snapshot as the copy of that neighbour, in place of any it held, whatever its version: the answer to the holder's own check is the owner's state at that moment, by construction. It confirms the copy.</summary>
        public void Set(ulong neighbourHandle, AccessSnapshot snapshot)
        {
            lock (m_lock)
                m_copies[neighbourHandle] = new Held { Snapshot = snapshot, ConfirmedAt = Clock() };
        }

        /// <summary>
        /// A neighbour pushed this snapshot. A push from a later start replaces the copy held; from the same start, one with a higher sequence replaces it, and one with the same sequence only confirms it; anything
        /// older is dropped.
        /// </summary>
        public AccessCopyOffer Offer(ulong neighbourHandle, AccessSnapshot snapshot)
        {
            lock (m_lock)
            {
                long now = Clock();
                if (m_copies.TryGetValue(neighbourHandle, out Held held) && !IsStale(held, now))
                {
                    AccessSnapshot current = held.Snapshot;
                    if (snapshot.StartedUtcTicks < current.StartedUtcTicks || (snapshot.StartedUtcTicks == current.StartedUtcTicks && snapshot.Sequence < current.Sequence))
                        return AccessCopyOffer.Older;
                    if (snapshot.StartedUtcTicks == current.StartedUtcTicks && snapshot.Sequence == current.Sequence)
                    {
                        held.ConfirmedAt = now;
                        return AccessCopyOffer.Same;
                    }
                }

                m_copies[neighbourHandle] = new Held { Snapshot = snapshot, ConfirmedAt = now };
                return AccessCopyOffer.Taken;
            }
        }

        /// <summary>The owner says the version the holder asked about is its current one: if that is the version held, the copy is confirmed (its thirty seconds start again). False when a different version, or none, is held.</summary>
        public bool Confirm(ulong neighbourHandle, long startedUtcTicks, long sequence)
        {
            lock (m_lock)
            {
                long now = Clock();
                if (!m_copies.TryGetValue(neighbourHandle, out Held held) || IsStale(held, now))
                    return false;
                if (held.Snapshot.StartedUtcTicks != startedUtcTicks || held.Snapshot.Sequence != sequence)
                    return false;
                held.ConfirmedAt = now;
                return true;
            }
        }

        /// <summary>The version of the copy held of that neighbour: what the holder sends with its next check. False when there is no current copy.</summary>
        public bool TryGetVersion(ulong neighbourHandle, out long startedUtcTicks, out long sequence)
        {
            startedUtcTicks = 0;
            sequence = 0;
            if (!TryGet(neighbourHandle, out AccessSnapshot snapshot))
                return false;
            startedUtcTicks = snapshot.StartedUtcTicks;
            sequence = snapshot.Sequence;
            return true;
        }

        /// <summary>The copy held of that neighbour, if there is one that has been confirmed within <see cref="AccessCopy.ExpirySeconds"/>.</summary>
        public bool TryGet(ulong neighbourHandle, out AccessSnapshot snapshot)
        {
            if (m_copies.TryGetValue(neighbourHandle, out Held held) && !IsStale(held, Clock()))
            {
                snapshot = held.Snapshot;
                return true;
            }
            snapshot = null;
            return false;
        }

        /// <summary>When (on <see cref="Clock"/>) the copy of that neighbour was last confirmed: false when there is no current copy.</summary>
        public bool TryGetConfirmedAt(ulong neighbourHandle, out long at)
        {
            if (m_copies.TryGetValue(neighbourHandle, out Held held) && !IsStale(held, Clock()))
            {
                at = held.ConfirmedAt;
                return true;
            }
            at = 0;
            return false;
        }

        /// <summary>Forgets the copy of that neighbour: with no copy the answer is "refused".</summary>
        public void Drop(ulong neighbourHandle)
        {
            lock (m_lock)
                m_copies.TryRemove(neighbourHandle, out _);
        }

        /// <summary>Takes the copies that have gone unconfirmed out of memory; returns how many. (<see cref="TryGet"/> already refuses them; this is the memory.)</summary>
        public int ExpireStale()
        {
            int dropped = 0;
            lock (m_lock)
            {
                long now = Clock();
                foreach (System.Collections.Generic.KeyValuePair<ulong, Held> pair in m_copies)
                {
                    if (IsStale(pair.Value, now) && m_copies.TryRemove(pair.Key, out _))
                        dropped++;
                }
            }
            return dropped;
        }

        private static bool IsStale(Held held, long now)
        {
            return now - held.ConfirmedAt > AccessCopy.ExpirySeconds * 1000L;
        }
    }
}

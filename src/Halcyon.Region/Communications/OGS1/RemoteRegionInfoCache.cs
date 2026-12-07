using System;
using System.Collections.Generic;
using Halcyon.Framework;

namespace Halcyon.Region.Communications.OGS1
{
    /// <summary>
    /// What this region remembers of the grid server's answers about regions it asked for by handle (review of brief 64b, item 3). It is bounded in size and in age: a region the grid knows is kept
    /// <see cref="FoundLifetime"/>, a region the grid answered "no such region" for <see cref="NotFoundLifetime"/> (short: a region that registers a moment after is found soon), the cache holds at most
    /// <see cref="Capacity"/> answers, and when it is full the expired answers go first and then the oldest. A grid that could not be asked (a transport failure, a timeout) is never recorded here: only
    /// an answer is, so a grid that is down for a minute is not remembered as "no such region" for longer than that.
    /// </summary>
    internal sealed class RemoteRegionInfoCache
    {
        /// <summary>The most answers held. The regions near one another are a few dozen; this leaves room for a large grid's far crossings.</summary>
        public const int Capacity = 512;

        public static readonly TimeSpan FoundLifetime = TimeSpan.FromMinutes(15);

        public static readonly TimeSpan NotFoundLifetime = TimeSpan.FromSeconds(60);

        public enum Answer { Unknown, Found, NotFound }

        private sealed class Entry
        {
            public RegionInfo Info;
            public long StoredAt;
            public long ExpiresAt;
        }

        private readonly Dictionary<ulong, Entry> _entries = new Dictionary<ulong, Entry>();
        private readonly Func<long> _nowMs;

        public RemoteRegionInfoCache() : this(() => Environment.TickCount64)
        {
        }

        public RemoteRegionInfoCache(Func<long> nowMilliseconds)
        {
            _nowMs = nowMilliseconds;
        }

        public int Count
        {
            get { lock (_entries) { return _entries.Count; } }
        }

        public Answer TryGet(ulong handle, out RegionInfo info)
        {
            info = null;
            lock (_entries)
            {
                if (!_entries.TryGetValue(handle, out Entry entry))
                    return Answer.Unknown;
                if (entry.ExpiresAt <= _nowMs())
                {
                    _entries.Remove(handle);
                    return Answer.Unknown;
                }
                info = entry.Info;
                return entry.Info != null ? Answer.Found : Answer.NotFound;
            }
        }

        /// <summary>The grid server answered with this region.</summary>
        public void SetFound(ulong handle, RegionInfo info)
        {
            Set(handle, info, FoundLifetime);
        }

        /// <summary>The grid server answered that it has no such region.</summary>
        public void SetNotFound(ulong handle)
        {
            Set(handle, null, NotFoundLifetime);
        }

        /// <summary>
        /// The region has said it is up again (an up message, a heartbeat) or down: whatever the cache holds for it, an address or "no such region", is dropped and the next question goes to the grid server.
        /// A region that moved to another process or port is announced the same way, and its old address must not outlive the announcement.
        /// </summary>
        /// <returns>Whether there was anything to drop.</returns>
        public bool Remove(ulong handle)
        {
            lock (_entries)
                return _entries.Remove(handle);
        }

        /// <summary>
        /// A call to <paramref name="host"/>:<paramref name="httpPort"/> was refused: the cached address of this region is dropped, but only if it is that address (another call may have replaced it already with
        /// the one the grid gives now, which is not doubted) and the grid server gave it at least <paramref name="minimumAge"/> ago (an address the grid said a moment ago is not doubted again by every call that
        /// fails: a region that is down for good would otherwise cost one grid question for each call that is refused).
        /// </summary>
        /// <returns>Whether the address was dropped.</returns>
        public bool RemoveIfRefused(ulong handle, string host, uint httpPort, TimeSpan minimumAge)
        {
            lock (_entries)
            {
                if (!_entries.TryGetValue(handle, out Entry entry) || entry.Info == null || !IsAddress(entry.Info, host, httpPort))
                    return false;
                if (_nowMs() - entry.StoredAt < (long)minimumAge.TotalMilliseconds)
                    return false;
                return _entries.Remove(handle);
            }
        }

        /// <summary>
        /// The region is known to be at <paramref name="host"/>:<paramref name="httpPort"/> (a heartbeat from a neighbour known at that address): a cached address that is another one is dropped, and one that is
        /// this one is kept, so that a neighbour that has not moved keeps its answer for the cache's whole lifetime.
        /// </summary>
        /// <returns>Whether an address was dropped.</returns>
        public bool RemoveIfNot(ulong handle, string host, uint httpPort)
        {
            lock (_entries)
            {
                if (!_entries.TryGetValue(handle, out Entry entry) || entry.Info == null || IsAddress(entry.Info, host, httpPort))
                    return false;
                return _entries.Remove(handle);
            }
        }

        private static bool IsAddress(RegionInfo info, string host, uint httpPort)
        {
            return info.HttpPort == httpPort && string.Equals(info.ExternalHostName, host, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>A region of this name the cache has, or null.</summary>
        public RegionInfo FindByName(string name)
        {
            lock (_entries)
            {
                long now = _nowMs();
                foreach (Entry entry in _entries.Values)
                {
                    if (entry.Info != null && entry.ExpiresAt > now && entry.Info.RegionName == name)
                        return entry.Info;
                }
            }
            return null;
        }

        private void Set(ulong handle, RegionInfo info, TimeSpan lifetime)
        {
            lock (_entries)
            {
                long now = _nowMs();
                if (!_entries.ContainsKey(handle) && _entries.Count >= Capacity)
                    MakeRoom(now);
                _entries[handle] = new Entry { Info = info, StoredAt = now, ExpiresAt = now + (long)lifetime.TotalMilliseconds };
            }
        }

        private void MakeRoom(long now)
        {
            List<ulong> expired = null;
            foreach (KeyValuePair<ulong, Entry> pair in _entries)
            {
                if (pair.Value.ExpiresAt <= now)
                    (expired ??= new List<ulong>()).Add(pair.Key);
            }
            if (expired != null)
            {
                foreach (ulong key in expired)
                    _entries.Remove(key);
                if (_entries.Count < Capacity)
                    return;
            }

            ulong oldestKey = 0;
            long oldest = long.MaxValue;
            foreach (KeyValuePair<ulong, Entry> pair in _entries)
            {
                if (pair.Value.StoredAt < oldest)
                {
                    oldest = pair.Value.StoredAt;
                    oldestKey = pair.Key;
                }
            }
            _entries.Remove(oldestKey);
        }
    }
}
